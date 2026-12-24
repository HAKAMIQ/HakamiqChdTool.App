using HakamiqChdTool.App.Services;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // The decision without a process, second by second.
    private static void TestVerifyStallRule()
    {
        static int? StoppedAt(Func<int, (double Cpu, ulong Io, long Output)> at, int seconds = 7200, Func<int, double>? clock = null)
        {
            var detector = new VerifyStallDetector(VerifyStallPolicy.Default.CpuBudget);
            for (int second = 0; second < seconds; second++)
            {
                (double cpu, ulong io, long output) = at(second);
                if (detector.Observe(TimeSpan.FromSeconds(cpu), io, output, TimeSpan.FromSeconds(clock?.Invoke(second) ?? second)) is not null)
                {
                    return second;
                }
            }

            return null;
        }

        AssertEqual(TimeSpan.FromSeconds(60), VerifyStallPolicy.Default.CpuBudget, "The budget of processor time.");
        AssertEqual<int?>(60, StoppedAt(static s => (s, 0, 0)), "A core at work with nothing to show for it is stopped after 60 s.");
        AssertEqual<int?>(360, StoppedAt(static s => (s, (ulong)Math.Min(s, 300), 0)), "The budget starts again with every byte read.");
        AssertEqual<int?>(360, StoppedAt(static s => (s, 0, Math.Min(s, 300))), "And with every sign of progress.");
        AssertEqual<int?>(120, StoppedAt(static s => (s / 2.0, 0, 0)), "At half speed it takes twice as long.");
        AssertEqual<int?>(60, StoppedAt(static s => (s * 8, 0, 0)), "Eight cores do not make it hasty.");
        AssertEqual<int?>(null, StoppedAt(static s => (1, 0, 0)), "Two hours without an answer from the disc are not a hang.");
        AssertEqual<int?>(null, StoppedAt(static s => (s, (ulong)(s / 59), 0)), "One read in 59 s of work is enough.");
        AssertEqual<int?>(null, StoppedAt(static s => (s, 0, s / 59)), "One sign of progress in 59 s of work is enough.");
        AssertEqual<int?>(null, StoppedAt(static s => (s * 0.008, 0, 0)), "A process that hardly gets the processor is not a hang.");
        AssertEqual<int?>(null, StoppedAt(static s => (s, 0, 0), 30, static s => s < 15 ? s : s + 36_000), "Ten hours of sleep of the computer do not count.");
    }
}
