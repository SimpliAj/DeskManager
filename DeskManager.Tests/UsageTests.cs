using DeskManager.Services;
using Xunit;

namespace DeskManager.Tests;

public class UsageTests : TempDirTest
{
    private static readonly DateTime Now = new(2026, 12, 4, 15, 0, 0);
    private string Settings => Path.Combine(Dir("claude"), "settings.json");

    private static string Answer(string id, int tokens, int day) =>
        $$$"""{"timestamp":"2026-12-{{{day:00}}}T12:00:00Z","message":{"id":"{{{id}}}","usage":{"output_tokens":{{{tokens}}} } } }""" + "\n";

    [Fact]
    public void Counts_each_answer_once_and_reads_on_where_it_stopped()
    {
        var usage = new ClaudeUsage(Dir("claude"));
        var file = Write(Dir("p"), "s.jsonl", Answer("a", 5, 3) + Answer("b", 10, 4) + Answer("b", 30, 4) + "{\"ü\":1}\n" + Answer("c", 7, 4).TrimEnd());
        Assert.Equal((35, 30), usage.Tokens(file, Now));

        File.AppendAllText(file, "\n" + Answer("d", 100, 4));
        Write(Dir(@"p\s\subagents"), "x.jsonl", Answer("e", 1000, 4));
        Assert.Equal((1142, 1137), usage.Tokens(file, Now));
    }

    [Theory]
    [InlineData("""{"model":"opus","statusLine":{"type":"command","command":"npx -y ccstatusline@latest","padding":0},"x":"ä & <b>"}""")]
    [InlineData("""{"model":"opus"}""")]
    public void Keeps_the_own_status_line(string before)
    {
        var usage = new ClaudeUsage(Dir("claude"));
        Write(Dir("claude"), "settings.json", before);

        Assert.Null(usage.Connect(true));
        Assert.True(usage.Connected);
        Assert.Contains("tee", File.ReadAllText(Settings));
        if (before.Contains("npx")) Assert.Contains("(npx -y ccstatusline@latest)", File.ReadAllText(Settings));

        Assert.Null(usage.Connect(false));
        Assert.Equal(before, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Settings), @"\r?\n *|(?<="":) ", ""));
    }

    [Fact]
    public void Leaves_unreadable_settings_alone()
    {
        Write(Dir("claude"), "settings.json", "{ broken");
        Assert.NotNull(new ClaudeUsage(Dir("claude")).Connect(true));
        Assert.Equal("{ broken", File.ReadAllText(Settings));
    }

    [Fact]
    public void Shows_limits_until_they_reset()
    {
        var usage = new ClaudeUsage(Dir("claude"));
        usage.Connect(true);
        long At(int hours) => new DateTimeOffset(Now.AddHours(hours)).ToUnixTimeSeconds();
        void Status(int used) => Write(Dir("claude"), "deskmanager-status.json",
            $$$"""{"rate_limits":{"five_hour":{"used_percentage":{{{used}}},"resets_at":{{{At(2)}}} },"seven_day":{"used_percentage":4,"resets_at":{{{At(50)}}} } } }""");

        Status(20);
        Assert.Equal([new("5 hours", 20, Now.AddHours(2)), new("Week", 4, Now.AddHours(50))], usage.Limits(Now));
        Status(12); // an idle session with old numbers
        Assert.Equal(20, usage.Limits(Now)[0].Percent);
        Assert.Equal("Week", Assert.Single(usage.Limits(Now.AddHours(3))).Name);
    }
}
