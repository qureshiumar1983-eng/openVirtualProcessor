using System.Text.Json;

namespace OpenVP.Core.Testing;

/// <summary>One step as it went, kept for a report (<see cref="TestRunOptions.CollectEvidence"/>).</summary>
public sealed record StepRecord(string Phase, int Index, string Kind, JsonElement Json, string Status, long DurationMs)
{
    public string? Place { get; init; }
    public string? Message { get; init; }
    public object? Expected { get; init; }
    public object? Actual { get; init; }
    /// <summary>How long a device took to answer (expectPortRx).</summary>
    public long? ReplyMs { get; init; }
}

public sealed record SignalChange(DateTimeOffset Time, string Signal, object? Value);

/// <summary>A picture of the panel that a screenshot step took.</summary>
public sealed record TestPicture(string Caption, byte[] Image);

/// <summary>What was seen during a test (its last attempt) and its teardown, or during the suite's teardown.</summary>
public sealed class TestEvidence
{
    /// <summary>For a whole run.</summary>
    public const int MaxSteps = 5000, MaxPictures = 12, MaxPictureBytes = 8 * 1024 * 1024;
    /// <summary>The last signal changes of a test that didn't pass.</summary>
    public const int MaxChanges = 100;

    public List<StepRecord> Steps { get; } = new();
    public int StepsLeftOut { get; set; }
    public IReadOnlyList<SignalChange> Changes { get; set; } = [];
    public List<TestPicture> Pictures { get; } = new();
}

/// <summary>Which panel to take a picture of. No IP ID: the slot's first panel project, else the generated panel. No page: what the panel shows now.</summary>
public sealed record PictureRequest(int Slot, uint? IpId, string? Page);

/// <summary>The picture, or why there is none.</summary>
public sealed record PictureResult(byte[]? Image, string? Problem);

/// <summary>
/// <c>{ "screenshot": "After power on" }</c>: a picture of the panel for the report. It checks nothing, so a computer that can't take one (no browser, or the
/// command line) only gets a note: a missing picture says nothing about the room.
/// </summary>
public static class ScreenshotStep
{
    public const string KindName = "screenshot";

    public static TestStepKind Kind { get; } = new()
    {
        Name = KindName, Options = ["ipId", "page"],
        Description = "Take a picture of the panel for the report: { \"screenshot\": \"After power on\", \"ipId\": \"03\", \"page\": \"Main\" }. The text is its caption. It never fails: where no picture can be taken the result has a note.",
        Validate = c => { Caption(c.Args); IpId(c.Args); },
        Run = async c =>
        {
            var (caption, ip) = (Caption(c.Args), IpId(c.Args));
            if (c.Options.TakePicture is not { } take || !c.Options.CollectEvidence) { c.Notes.Add($"No picture of “{caption}”: this run can't take pictures."); return; }
            var r = await take(new PictureRequest(c.Slot.Number, ip, c.Args.String("page")), c.Cancel).WaitAsync(c.Cancel);
            if (r.Image is { } image) c.Pictures.Add(new TestPicture(caption, image));
            else c.Notes.Add($"No picture of “{caption}”: {r.Problem}");
        }
    };

    private static string Caption(TestStepArgs a)
    {
        var t = a.MainText("a caption").Trim();
        return t.Length is > 0 and <= 200 ? t : throw new TestSuiteFormatException("\"screenshot\" is the picture's caption, 1 to 200 characters.");
    }

    private static uint? IpId(TestStepArgs a)
    {
        if (a.String("ipId") is not { } s) return null;
        try { return PanelUi.ParseIpId(s); }
        catch (PanelUiException e) { throw new TestSuiteFormatException($"\"ipId\" in screenshot: {e.Message}"); }
    }
}
