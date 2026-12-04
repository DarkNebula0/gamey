using Gamey.Core.Diagnostics;

namespace Gamey.Core.Tests.Diagnostics;

public class D3DMetalLogTests
{
    private static string Line(int pid, string msg, string time = "2026-12-03 22:03:27.751000+0100") =>
        $$"""{"messageType":"Error","subsystem":"D3DMetal","processID":{{pid}},"timestamp":"{{time}}","eventMessage":"{{msg}}","processImagePath":"/x/wine"}""";

    [Fact]
    public void Failed_pipelines_and_stages_are_counted_per_process()
    {
        var text = string.Join("\n",
            "Filtering the log data using \"subsystem == D3DMetal\"",                 // not an event: skipped
            Line(1, "[D3D12GraphicsPipelineState:42][ERROR] Failed to compile a pipeline, marking PSO(7) as no-op"),
            Line(1, "[CompileGraphicsPipelineStages:9][ERROR] Failed to compile fragment function"),
            Line(1, "[D3D12GraphicsPipelineState:42][ERROR] Failed to compile a pipeline, marking PSO(8) as no-op"),
            Line(1, "Failed to compile stage Fragment - error:5, <private>"),
            Line(1, "Unsupported: D3D12GraphicsCommandListMPL::EndQuery"),
            Line(2, "Unsupported: D3D11 timestamp query", "2026-12-03 22:10:00.000000+0100"));

        var r = D3DMetalLog.Summarize(D3DMetalLog.Parse(text));

        Assert.Equal(2, r.Count);
        var dx12 = r[0];
        Assert.Equal((1, "D3D12", 2), (dx12.Pid, dx12.Api, dx12.FailedPipelines));
        Assert.Equal(1, dx12.FailedStages["Fragment (error 5)"]);
        Assert.Empty(dx12.Other);                                                     // the "fragment function" line is part of the pipeline count
        Assert.False(dx12.Healthy);
        Assert.Equal((2, "D3D11", true), (r[1].Pid, r[1].Api, r[1].Healthy));
    }

    [Fact]
    public void Redacted_compiler_text_sets_the_flag_and_is_not_counted_as_detail()
    {
        var r = D3DMetalLog.Summarize(D3DMetalLog.Parse(Line(1, "Failed to compile stage Fragment - error:5, <private>")))[0];
        Assert.True(r.DetailsRedacted);
        Assert.Empty(r.FailedStageDetails);
    }

    [Fact]
    public void Unredacted_compiler_text_is_kept_in_full_and_counted()
    {
        var longText = "program_source:120:9: error: use of undeclared identifier 'simd_atomic_fetch_add' " + new string('x', 1500);
        var text = string.Join("\n",
            Line(1, $"Failed to compile stage Fragment - error:5, {longText}"),
            Line(1, $"Failed to compile stage Fragment - error:5, {longText}"),
            Line(1, "Failed to compile stage Vertex - error:3, other reason"));

        var r = D3DMetalLog.Summarize(D3DMetalLog.Parse(text))[0];

        Assert.False(r.DetailsRedacted);
        Assert.Equal(2, r.FailedStageDetails[longText]);
        Assert.Equal(1, r.FailedStageDetails["other reason"]);
        Assert.Equal(2, r.FailedStages["Fragment (error 5)"]);
    }

    [Fact]
    public void Nothing_logged_gives_no_reports() => Assert.Empty(D3DMetalLog.Summarize(D3DMetalLog.Parse("")));
}
