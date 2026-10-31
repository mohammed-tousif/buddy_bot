using System.Diagnostics;
using Buddy.Core.Common;
using Buddy.Core.Conversation;

namespace Buddy.App;

/// <summary>
/// Measurement-only driver (enabled with --perf-text "a|b" [--perf-repeat N]). Sends typed turns through the normal
/// controller, waits for each answer, ends the session, and logs process memory so scripts/measure-perf.ps1 can
/// observe active-call memory and growth across repeated sessions. It is never active in normal use.
/// </summary>
internal static class PerfDriver
{
    public static async Task RunAsync(AppHost host, string[] args)
    {
        var texts = Arg(args, "--perf-text")?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? [];
        int repeat = int.TryParse(Arg(args, "--perf-repeat"), out var r) ? r : 1;
        if (texts.Length == 0 || host.Controller is not { } controller) return;
        Log.Info($"perf: start ({texts.Length} message(s) x {repeat})");
        for (int i = 0; i < repeat; i++)
        {
            foreach (var text in texts)
            {
                var done = new TaskCompletionSource();
                void OnCaption(Caption c) { if (c.Role == "assistant" && c.Final) done.TrySetResult(); }
                controller.CaptionReceived += OnCaption;
                controller.SendText(text);
                await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(40)));
                controller.CaptionReceived -= OnCaption;
                while (controller.Status.Activity != ActivityState.Idle) await Task.Delay(100);
                LogMemory($"perf: turn done (iteration {i + 1})");
            }
            controller.EndSession();
            await Task.Delay(500);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Task.Delay(2000);
        LogMemory("perf: finished");
    }

    private static void LogMemory(string label)
    {
        using var p = Process.GetCurrentProcess();
        Log.Info($"{label}; private={p.PrivateMemorySize64 / 1048576.0:0.0} MB ws={p.WorkingSet64 / 1048576.0:0.0} MB managed={GC.GetTotalMemory(false) / 1048576.0:0.0} MB");
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
