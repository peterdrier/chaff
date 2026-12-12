using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace CorpusAudit.Tests;

public sealed class CheckoutTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void CheckoutRefusesLocalChangesBeforeSwitchingOrBuilding(bool staged, bool alreadyAtCommit)
    {
        using var repo = new TemporaryDirectory();
        var (previous, current) = Initialize(repo.Path);
        var source = Path.Combine(repo.Path, "source.cs");
        var pin = Path.Combine(repo.Path, "global.json");
        File.WriteAllText(source, "// Local work");
        File.WriteAllText(pin, "{ }\r\n");
        if (staged)
            Shell.Git(repo.Path, "add", "source.cs");
        var before = Shell.Git(repo.Path, "status", "--porcelain");

        var error = Assert.Throws<InvalidOperationException>(() => Audit.Checkout(Entry(alreadyAtCommit ? current : previous), repo.Path));

        Assert.Contains("has local changes", error.Message);
        Assert.Equal(current, Shell.Git(repo.Path, "rev-parse", "HEAD"));
        Assert.Equal(before, Shell.Git(repo.Path, "status", "--porcelain"));
        Assert.Equal("// Local work", File.ReadAllText(source));
        Assert.Equal("{ }\r\n", File.ReadAllText(pin));
    }

    [Fact]
    public void CheckoutRefusesUntrackedPinBeforeSwitchingCommits()
    {
        using var repo = new TemporaryDirectory();
        var (previous, current) = Initialize(repo.Path);
        File.WriteAllText(Path.Combine(repo.Path, "global.json"), "{}");

        var error = Assert.Throws<InvalidOperationException>(() => Audit.Checkout(Entry(previous), repo.Path));

        Assert.Contains("has local changes", error.Message);
        Assert.Equal(current, Shell.Git(repo.Path, "rev-parse", "HEAD"));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(repo.Path, "global.json")));
    }

    [Fact]
    public void CheckoutDoesNotOverwriteIgnoredFileOnSwitch()
    {
        using var repo = new TemporaryDirectory();
        var (_, current) = Initialize(repo.Path);
        var ignored = Path.Combine(repo.Path, "generated.cs");
        File.WriteAllText(ignored, "// Tracked in target");
        Shell.Git(repo.Path, "add", "-f", "generated.cs");
        Commit(repo.Path);
        var target = Shell.Git(repo.Path, "rev-parse", "HEAD");
        Shell.Git(repo.Path, "checkout", "--detach", current);
        File.WriteAllText(ignored, "// Local ignored file");
        Shell.Git(repo.Path, "remote", "add", "origin", repo.Path);

        Assert.Throws<InvalidOperationException>(() => Audit.Checkout(Entry(target), repo.Path));

        Assert.Equal(current, Shell.Git(repo.Path, "rev-parse", "HEAD"));
        Assert.Equal("// Local ignored file", File.ReadAllText(ignored));
    }

    [Theory]
    [InlineData("absent", false)]
    [InlineData("absent", true)]
    [InlineData("untracked", false)]
    [InlineData("untracked", true)]
    [InlineData("tracked", false)]
    [InlineData("tracked", true)]
    public void SdkPinRestoresOriginalBytesOrAbsence(string originalState, bool buildFails)
    {
        using var repo = new TemporaryDirectory();
        var (_, head) = Initialize(repo.Path);
        var path = Path.Combine(repo.Path, "global.json");
        byte[]? original = null;
        if (originalState != "absent")
        {
            original = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("{\r\n  // local pin\r\n  \"msbuild-sdks\": { \"Extra\": \"1.0\" },\r\n}\r\n")];
            File.WriteAllBytes(path, original);
        }
        if (originalState == "tracked")
        {
            Shell.Git(repo.Path, "add", "global.json");
            Commit(repo.Path);
            head = Shell.Git(repo.Path, "rev-parse", "HEAD");
        }

        Audit.Checkout(Entry(head), repo.Path);
        var before = Shell.Git(repo.Path, "status", "--porcelain");

        if (buildFails)
            Assert.Throws<BuildFailure>(Build);
        else
            Build();

        Assert.Equal(before, Shell.Git(repo.Path, "status", "--porcelain"));
        if (original is null)
            Assert.False(File.Exists(path));
        else
            Assert.Equal(original, File.ReadAllBytes(path));

        void Build()
        {
            using var pin = SdkPin.Apply(repo.Path, "10.0.100");
            var json = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.Equal("10.0.100", json["sdk"]!["version"]!.GetValue<string>());
            if (original is not null)
                Assert.Equal("1.0", json["msbuild-sdks"]!["Extra"]!.GetValue<string>());
            if (buildFails)
                throw new BuildFailure();
        }
    }

    [Fact]
    public void InvalidPinIsUntouched()
    {
        using var repo = new TemporaryDirectory();
        var path = Path.Combine(repo.Path, "global.json");
        File.WriteAllText(path, "[true]");

        Assert.Throws<System.Text.Json.JsonException>(() => SdkPin.Apply(repo.Path, "10.0.100"));

        Assert.Equal("[true]", File.ReadAllText(path));
    }

    private static CorpusEntry Entry(string commit) => new() { Name = "Repo", Repo = "fixture", Commit = commit, Category = "test", Targets = ["Repo.csproj"], Sdk = "10.0.100" };

    private static (string Previous, string Current) Initialize(string dir)
    {
        Shell.Git(dir, "init", "-q");
        Shell.Git(dir, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(dir, ".gitignore"), "generated.cs\n");
        File.WriteAllText(Path.Combine(dir, "source.cs"), "// First\n");
        Shell.Git(dir, "add", ".");
        Commit(dir);
        var previous = Shell.Git(dir, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(dir, "source.cs"), "// Second\n");
        Shell.Git(dir, "add", "source.cs");
        Commit(dir);
        return (previous, Shell.Git(dir, "rev-parse", "HEAD"));
    }

    private static void Commit(string dir) => Shell.Git(dir, "-c", "user.name=Corpus Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", "commit", "-qm", "Snapshot");

    private sealed class BuildFailure : Exception;
}
