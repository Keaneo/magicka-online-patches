using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Magicka.Revival.Runtime;

namespace Magicka.Revival.Lab;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "peer") return await Peers.Run();
        if (args.Length > 1 || args.Length == 1 && args[0] != "run")
        { Console.Error.WriteLine("Usage: Magicka.Revival.Lab [run]"); return 2; }
        return await Run();
    }

    private static async Task<int> Run()
    {
        Guid run = Guid.NewGuid();
        string output = Path.Combine(FindRoot(), "artifacts", "lab", run.ToString("N"));
        Directory.CreateDirectory(output);
        List<ScenarioResult> results = new List<ScenarioResult>();
        foreach (string scenario in Peers.Scenarios)
        {
            ScenarioResult result = await RunScenario(scenario, Path.Combine(output, scenario));
            results.Add(result);
            Console.WriteLine((result.Success ? "PASS " : "FAIL ") + scenario + (result.Error == null ? "" : ": " + result.Error));
        }
        CleanupResult cleanup = await VerifyOwnedCleanup(Path.Combine(output, "cleanup-probe"));
        Console.WriteLine((cleanup.Success ? "PASS " : "FAIL ") + "owned-process-timeout-cleanup" +
            (cleanup.Error == null ? "" : ": " + cleanup.Error));
        bool success = results.Count == Peers.Scenarios.Length && results.All(r => r.Success) && cleanup.Success;
        var report = new {
            schemaVersion = 1, evidenceKind = "authored-loopback-processes", runId = run,
            success, gameLaunched = false, steamInitialized = false,
            nativeGameDispatchTested = false, productionSteamMatchmakingTested = false,
            testProtocol = "MOL1/1", maximumFixturePayloadBytes = Wire.MaximumPayload,
            runtimeTarget = "net8.0", runtimeSha256 = Hash(typeof(PacketReaderGuard).Assembly.Location),
            scenarios = results, ownedProcessTimeoutCleanup = cleanup
        };
        string reportPath = Path.Combine(output, "report.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, Json) + Environment.NewLine);
        Console.WriteLine("Loopback process fixture: " + results.Count(r => r.Success) + "/" + results.Count +
            " scenarios passed; timeout cleanup " + (cleanup.Success ? "passed" : "failed") + ".");
        Console.WriteLine("Evidence: " + reportPath);
        Console.WriteLine("No Magicka or Steam execution; no gameplay or performance success claimed.");
        return success ? 0 : 1;
    }

    private static async Task<ScenarioResult> RunScenario(string scenario, string output)
    {
        Directory.CreateDirectory(output);
        Stopwatch elapsed = Stopwatch.StartNew();
        ScenarioResult result = new ScenarioResult { Scenario = scenario };
        PeerProcess host = null, client = null;
        using CancellationTokenSource deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            Guid session = Guid.NewGuid();
            // Private stdin only. This ephemeral token is never included in argv or reports.
            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            host = PeerProcess.Start("host");
            result.HostProcessId = host.Id;
            await host.Configure(new PeerConfig("host", scenario, session, token, 0), deadline.Token);
            string readyLine = await host.FirstLine.WaitAsync(deadline.Token) ?? throw new InvalidDataException("Host exited before readiness.");
            Ready ready = JsonSerializer.Deserialize<Ready>(readyLine) ?? throw new InvalidDataException("Invalid host readiness.");
            if (ready.Port < 1 || ready.Port > 65535 || ready.Session != session || ready.ProcessId != host.Id)
                throw new InvalidDataException("Readiness does not match owned host.");
            client = PeerProcess.Start("client");
            result.ClientProcessId = client.Id;
            await client.Configure(new PeerConfig("client", scenario, session, token, ready.Port), deadline.Token);
            await Task.WhenAll(host.WaitForExit(deadline.Token), client.WaitForExit(deadline.Token));
            PeerResult hostResult = await host.ReadResult(deadline.Token);
            PeerResult clientResult = await client.ReadResult(deadline.Token);
            result.Host = hostResult; result.Client = clientResult;
            Validate(scenario, hostResult, clientResult);
            result.Success = true;
        }
        catch (Exception error) { result.Error = Describe(error); }
        finally
        {
            List<string> errors = await FinishPeers(output, client, host);
            if (errors.Count > 0) { result.Success = false; result.Error = JoinError(result.Error, String.Join("; ", errors)); }
            result.HostExitCode = host?.ExitCode; result.ClientExitCode = client?.ExitCode;
        }
        result.ElapsedMilliseconds = elapsed.ElapsedMilliseconds;
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(result, Json) + Environment.NewLine);
        return result;
    }

    // Exercise the parent's cancellation/finally path using only owned lab children.
    // They wait for stdin, never receive a configuration, and must be terminated.
    private static async Task<CleanupResult> VerifyOwnedCleanup(string output)
    {
        Directory.CreateDirectory(output);
        CleanupResult result = new CleanupResult();
        PeerProcess host = null, client = null;
        try
        {
            host = PeerProcess.Start("host"); result.HostProcessId = host.Id;
            client = PeerProcess.Start("client"); result.ClientProcessId = client.Id;
            using CancellationTokenSource deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            try { await Task.WhenAll(host.WaitForExit(deadline.Token), client.WaitForExit(deadline.Token)); }
            catch (OperationCanceledException) { result.DeadlineObserved = true; }
        }
        catch (Exception error) { result.Error = Describe(error); }
        finally
        {
            List<string> errors = await FinishPeers(output, client, host);
            if (errors.Count > 0) result.Error = JoinError(result.Error, String.Join("; ", errors));
            result.HostExitCode = host?.ExitCode; result.ClientExitCode = client?.ExitCode;
        }
        result.Success = result.DeadlineObserved && result.HostProcessId > 0 && result.ClientProcessId > 0 &&
            result.HostProcessId != result.ClientProcessId && result.HostExitCode.HasValue && result.ClientExitCode.HasValue &&
            result.Error == null;
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(result, Json) + Environment.NewLine);
        return result;
    }

    private static async Task<List<string>> FinishPeers(string output, params PeerProcess[] peers)
    {
        List<string> errors = new List<string>();
        foreach (PeerProcess peer in peers.Where(p => p != null))
        {
            // Each cleanup is attempted independently. One failure cannot abandon the other peer.
            try { await peer.DisposeAsync(); } catch (Exception error) { errors.Add(peer.Role + " cleanup: " + Describe(error)); }
            try { await peer.SaveDiagnostics(output); } catch (Exception error) { errors.Add(peer.Role + " diagnostics: " + Describe(error)); }
        }
        return errors;
    }

    private static void Validate(string scenario, PeerResult host, PeerResult client)
    {
        if (!host.Success || !client.Success || host.ProcessId == client.ProcessId || host.ProcessId == Environment.ProcessId ||
            client.ProcessId == Environment.ProcessId || host.Role != "host" || client.Role != "client" ||
            host.Scenario != scenario || client.Scenario != scenario)
            throw new InvalidDataException("Child identity/result mismatch.");
        bool authenticated = scenario != "bad-auth";
        int expectedAccepted = scenario == "stale-tail" ? 2 :
            scenario == "replayed-sequence" ? 1 :
            scenario is "baseline" or "fragmented" or "delayed" or "burst" ? Peers.PacketCount(scenario) : 0;
        int expectedAcks = scenario == "stale-tail" ? 3 : expectedAccepted;
        if (host.Authenticated != authenticated || client.Authenticated != authenticated ||
            host.AcceptedPackets != expectedAccepted || client.Acknowledgements != expectedAcks ||
            host.RejectedPackets != (scenario == "stale-tail" ? 1 : 0) ||
            host.SharedReaderExhausted != (scenario == "stale-tail") ||
            host.ExpectedRejection != Peers.ExpectedFault(scenario) ||
            client.ObservedDisconnect != (Peers.ExpectedFault(scenario) != null || scenario == "clean-disconnect") ||
            host.ObservedDisconnect != (scenario == "clean-disconnect"))
            throw new InvalidDataException("Scenario milestones were incomplete or unexpected.");
    }

    private static string FindRoot()
    {
        DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Magicka.Revival.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Cannot locate standalone patch repository.");
    }
    private static string Hash(string file) { using FileStream stream = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(); }
    private static string Describe(Exception error) => error.GetType().Name + ": " + error.Message;
    private static string JoinError(string existing, string addition) => existing == null ? addition : existing + "; " + addition;

    private sealed class ScenarioResult
    {
        public string Scenario { get; set; }
        public bool Success { get; set; }
        public long ElapsedMilliseconds { get; set; }
        public int HostProcessId { get; set; }
        public int ClientProcessId { get; set; }
        public int? HostExitCode { get; set; }
        public int? ClientExitCode { get; set; }
        public PeerResult Host { get; set; }
        public PeerResult Client { get; set; }
        public string Error { get; set; }
    }

    private sealed class CleanupResult
    {
        public bool Success { get; set; }
        public bool DeadlineObserved { get; set; }
        public int HostProcessId { get; set; }
        public int ClientProcessId { get; set; }
        public int? HostExitCode { get; set; }
        public int? ClientExitCode { get; set; }
        public string Error { get; set; }
    }

    private sealed class PeerProcess : IAsyncDisposable
    {
        private readonly Process process;
        private readonly TaskCompletionSource<string> firstLine = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task<string> output;
        private readonly Task<string> error;
        private string outputReadError;
        internal string Role { get; }
        internal int Id { get; }
        internal int? ExitCode { get; private set; }
        internal Task<string> FirstLine => firstLine.Task;

        private PeerProcess(Process process, string role)
        {
            this.process = process; Role = role; Id = process.Id;
            output = DrainOutput(); error = process.StandardError.ReadToEndAsync();
        }

        private async Task<string> DrainOutput()
        {
            StringBuilder captured = new StringBuilder();
            try
            {
                string line;
                while ((line = await process.StandardOutput.ReadLineAsync()) != null)
                { firstLine.TrySetResult(line); captured.AppendLine(line); }
            }
            catch (Exception failure) { outputReadError = Describe(failure); }
            finally { firstLine.TrySetResult(null); }
            return captured.ToString();
        }

        internal static PeerProcess Start(string role)
        {
            string processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Current executable is unavailable.");
            ProcessStartInfo start = new ProcessStartInfo(processPath) {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            start.ArgumentList.Add("peer");
            Process process = Process.Start(start) ?? throw new InvalidOperationException("Peer did not start.");
            return new PeerProcess(process, role);
        }

        internal async Task Configure(PeerConfig config, CancellationToken cancellation)
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(config).AsMemory(), cancellation);
            process.StandardInput.Close();
        }
        internal Task WaitForExit(CancellationToken cancellation) => process.WaitForExitAsync(cancellation);

        internal async Task<PeerResult> ReadResult(CancellationToken cancellation)
        {
            string stdout = await output.WaitAsync(cancellation), stderr = await error.WaitAsync(cancellation);
            ExitCode = process.ExitCode;
            if (ExitCode != 0) throw new InvalidDataException(Role + " exited " + ExitCode + ": " + stdout.Trim() + " " + stderr.Trim());
            if (outputReadError != null) throw new IOException(outputReadError);
            string[] lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length != (Role == "host" ? 2 : 1)) throw new InvalidDataException("Unexpected " + Role + " output.");
            PeerResult result = JsonSerializer.Deserialize<PeerResult>(lines[^1]) ?? throw new InvalidDataException("Missing " + Role + " result.");
            if (result.ProcessId != Id) throw new InvalidDataException("Peer PID differs from owned process.");
            return result;
        }

        internal async Task SaveDiagnostics(string directory)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, Role + "-stdout.txt"), await output.WaitAsync(TimeSpan.FromSeconds(3)));
            await File.WriteAllTextAsync(Path.Combine(directory, Role + "-stderr.txt"), await error.WaitAsync(TimeSpan.FromSeconds(3)));
            if (outputReadError != null) await File.WriteAllTextAsync(Path.Combine(directory, Role + "-output-error.txt"), outputReadError);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                }
                ExitCode = process.ExitCode;
                await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(3));
            }
            finally { process.Dispose(); }
        }
    }
}
