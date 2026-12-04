using Gamey.Core.Diagnostics;
using Xunit;

namespace Gamey.Core.Tests.Diagnostics;

public class GpuCaptureTests : IDisposable
{
    private readonly string _bottle = Directory.CreateTempSubdirectory("gamey-capture").FullName;
    public void Dispose() => Directory.Delete(_bottle, true);

    [Fact]
    public void Ready_only_when_the_newest_shim_log_waits_for_a_trigger()
    {
        Assert.False(GpuCapture.IsReady(_bottle));
        var logs = Directory.CreateDirectory(Path.Combine(_bottle, "logs")).FullName;
        File.WriteAllText(Path.Combine(logs, "d3dm-pso-1.log"), "shim active: …\ncapture ready: touch …\n");
        Assert.True(GpuCapture.IsReady(_bottle));
        var newer = Path.Combine(logs, "d3dm-pso-2.log");
        File.WriteAllText(newer, "shim active: …\n");                    // a later run without the tag
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddMinutes(1));
        Assert.False(GpuCapture.IsReady(_bottle));
    }

    [Fact]
    public void The_trigger_carries_duration_and_name()
    {
        Directory.CreateDirectory(Path.Combine(_bottle, "logs"));
        GpuCapture.Trigger(_bottle, 250, "black");
        Assert.Equal("250 black", File.ReadAllText(GpuCapture.TriggerPath(_bottle)));
        GpuCapture.Trigger(_bottle, 150);
        Assert.Equal("150", File.ReadAllText(GpuCapture.TriggerPath(_bottle)));
    }

    [Fact]
    public void A_capture_is_complete_only_with_its_done_line_after_the_trigger()
    {
        var log = Path.Combine(Directory.CreateDirectory(Path.Combine(_bottle, "logs")).FullName, "d3dm-pso-7.log");
        File.WriteAllText(log, "capture ready: …\ncapture t=1.0 started: 150 ms -> /x/old.gputrace\ncapture t=2.0 done: /x/old.gputrace\n");
        var known = GpuCapture.LineCount(log);                           // an earlier capture must not count
        Assert.Equal(new GpuCapture.State(null, null, null), GpuCapture.Read(log, known));

        File.AppendAllText(log, "capture t=9.0 started: 150 ms -> /x/capture-black-7-2.gputrace\n");
        var st = GpuCapture.Read(log, known);
        Assert.Equal("/x/capture-black-7-2.gputrace", st.Started);
        Assert.Null(st.Done);                                             // still writing: not complete

        File.AppendAllText(log, "capture t=99.0 done: /x/capture-black-7-2.gputrace\n");
        Assert.Equal("/x/capture-black-7-2.gputrace", GpuCapture.Read(log, known).Done);
    }
}
