using DeskManager.Services;
using Xunit;

namespace DeskManager.Tests;

public class SessionTests : TempDirTest
{
    private const string A = "11111111-1111-1111-1111-111111111111", B = "22222222-2222-2222-2222-222222222222", C = "33333333-3333-3333-3333-333333333333";
    private static readonly DateTime Now = new(2026, 12, 4, 15, 0, 0);

    private List<AiSession> Find() => SessionFinder.Find(Dir("claude"), Dir("codex"), Now, pid => pid == 7);

    private void Session(string folder, string id, DateTime changed, params string[] lines) =>
        File.SetLastWriteTime(Write(Dir(folder), id + ".jsonl", string.Join("\n", lines)), changed);

    [Fact]
    public void Lists_claude_sessions_with_title_folder_and_state()
    {
        Session(@"claude\projects\p", A, Now.AddMinutes(-5), """{"type":"user","cwd":"C:\\x","entrypoint":"cli","message":{"content":"fix it"}}""",
            """{"type":"ai-title","aiTitle":"Old"}""", """{"type":"ai-title","aiTitle":"Fix the bug"}""", """{"type":"assis""");
        Session(@"claude\projects\p", B, Now.AddDays(-1), """{"type":"user","cwd":"C:\\y","message":{"content":"<tag>"}}""", """{"type":"user","message":{"content":[{"type":"text","text":"hello there"}]}}""");
        Session(@"claude\projects\p", C, Now, """{"type":"user","cwd":"C:\\z","entrypoint":"sdk-cli"}""");
        Session(@"claude\projects\p", "not & an id", Now, """{"type":"user","cwd":"C:\\z"}""");
        Session(@"claude\projects\p\sub\agents", C, Now, """{"type":"user","cwd":"C:\\z"}""");
        Write(Dir(@"claude\sessions"), "7.json", $$"""{"pid":7,"sessionId":"{{B}}","status":"waiting"}""");
        Write(Dir(@"claude\sessions"), "8.json", $$"""{"pid":8,"sessionId":"{{A}}","status":"busy"}""");

        Assert.Equal([new("claude", B, "hello there", @"C:\y", "needs you", 7), new("claude", A, "Fix the bug", @"C:\x", "5 min ago")], Find());
    }

    [Fact]
    public void Lists_codex_sessions()
    {
        Session(@"codex\sessions\2026\12\04", "rollout-1", Now.AddHours(-2), $$$"""{"type":"session_meta","payload":{"id":"{{{A}}}","cwd":"C:\\x","source":"cli"}}""",
            """{"type":"response_item","payload":{"role":"user","content":[{"text":"<environment_context>"}]}}""",
            """{"type":"response_item","payload":{"role":"user","content":[{"text":"make a game"}]}}""");
        Assert.Equal([new("codex", A, "make a game", @"C:\x", "2 h ago")], Find());
    }

    [Fact]
    public void Finds_nothing_without_assistants() => Assert.Empty(Find());
}
