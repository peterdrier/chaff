using System.Diagnostics;
using System.Text;

namespace CorpusAudit;

internal sealed record ProcessResult(int ExitCode, string Output, TimeSpan Elapsed, bool TimedOut);

internal static class Shell
{
    // Inherited from a parent `dotnet run` these would pin every child build to the harness's own SDK.
    private static readonly string[] ScrubbedVariables =
        ["MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly", "DOTNET_HOST_PATH"];

    public static ProcessResult Run(string fileName, IEnumerable<string> args, string workingDirectory, string? logPath = null, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        foreach (var name in ScrubbedVariables)
            psi.Environment.Remove(name);
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        // Shallow clones have no history: version-from-git tools must not need it.
        psi.Environment["NBGV_GitEngine"] = "Disabled";
        // Build-time tools that target an older runtime than the installed ones (Markdig's SpecFileGen is net8.0).
        psi.Environment["DOTNET_ROLL_FORWARD"] = "Major";

        var output = new StringBuilder();
        void Append(string? line)
        {
            if (line is null)
                return;
            lock (output)
                output.AppendLine(line);
        }

        var stopwatch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => Append(e.Data);
        process.ErrorDataReceived += (_, e) => Append(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var timedOut = !process.WaitForExit(timeout ?? Timeout.InfiniteTimeSpan);
        if (timedOut)
            process.Kill(entireProcessTree: true);
        process.WaitForExit();
        stopwatch.Stop();

        var text = output.ToString();
        if (logPath is not null)
            File.WriteAllText(logPath, text);
        return new ProcessResult(timedOut ? -1 : process.ExitCode, text, stopwatch.Elapsed, timedOut);
    }

    public static string Git(string repoDir, params string[] args)
    {
        var result = Run("git", args, repoDir);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed in {repoDir}:\n{result.Output}");
        return result.Output.Trim();
    }
}
