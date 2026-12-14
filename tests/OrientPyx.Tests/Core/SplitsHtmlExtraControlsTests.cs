using System.Text;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.DataAccess.Documents;
using Xunit;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The HTML splits' «КП поза дистанцією» switch on a free-order course group (scatter / relay leg course): it shows only
/// where a runner has a greyed punch, and the page carries what the unticked mode needs — the pads that keep a
/// closed-up row as wide as the header and the leg counted from the previous course control.
/// </summary>
public sealed class SplitsHtmlExtraControlsTests
{
    [Fact]
    public void CourseGroupWithAnOffCoursePunchGetsTheSwitch()
    {
        var html = Render(hasPoints: false, Runner("1", ("31", true, 60), ("40", false, 80), ("32", true, 100)),
            Runner("2", ("31", true, 50), ("32", true, 90)));

        Assert.Contains("class=\"extra-toggle\"", html);
        Assert.Contains("Показати КП поза дистанцією", html);
        // Runner 1 closes up to 2 course controls = the widest course passage: no pad. Runner 2 has 3 positions in the
        // header, 2 cells of its own — one trailing blank, hidden when unticked, and no pad either.
        Assert.DoesNotContain("empty x-pad\"", html);
        Assert.Equal(2, Count(html, "empty x-blank\"")); // runner 2: top + leg row
        Assert.Contains("<th class=\"col-cp x-col\">", html); // КП-3 is needed only by the greyed punch
        // Runner 1's leg to 32: 0:20 from the off-course 40, 0:40 from 31 once 40 is hidden.
        Assert.Contains("<span class=\"leg own-leg\">0:20</span><span class=\"leg course-leg\">0:40</span>", html);
    }

    [Fact]
    public void ShorterCourseRowIsPaddedOnceTheGreyedPunchesHide()
    {
        var html = Render(hasPoints: false, Runner("1", ("31", true, 60), ("32", true, 80), ("33", true, 100)),
            Runner("2", ("31", true, 50), ("40", false, 70), ("41", false, 80)));

        // Runner 2: 1 course control of 3 ⇒ 2 pads per row (top + leg) shown only when unticked.
        Assert.Equal(4, Count(html, "empty x-pad\""));
    }

    [Fact]
    public void NoSwitchWithoutGreyedPunchesOrInAScoredGroup()
    {
        Assert.DoesNotContain("class=\"extra-toggle\"",
            Render(hasPoints: false, Runner("1", ("31", true, 60), ("32", true, 100))));
        Assert.DoesNotContain("class=\"extra-toggle\"",
            Render(hasPoints: true, Runner("1", ("31", true, 60), ("40", false, 100))));
    }

    private static int Count(string html, string what)
    {
        var n = 0;
        for (var i = html.IndexOf(what, StringComparison.Ordinal); i >= 0; i = html.IndexOf(what, i + 1, StringComparison.Ordinal))
            n++;
        return n;
    }

    private static SplitExportRow Runner(string number, params (string Code, bool OnCourse, int Seconds)[] punches)
    {
        var passage = new List<PassagePunch>();
        var previous = 0;
        foreach (var (code, onCourse, seconds) in punches)
        {
            passage.Add(new PassagePunch(passage.Count + 1, code, onCourse, null,
                Leg: null, Elapsed: TimeSpan.FromSeconds(seconds), DisplayLeg: TimeSpan.FromSeconds(seconds - previous)));
            previous = seconds;
        }
        passage.Add(new PassagePunch(passage.Count + 1, "F", true, null, null, TimeSpan.FromSeconds(previous + 10),
            PassageKind.Finish));
        return new SplitExportRow(number, "Runner " + number, "", "0:01:00", number, "", true, "", "",
            new SplitsView { Layout = SplitsLayout.Scored, Passage = passage });
    }

    private static string Render(bool hasPoints, params SplitExportRow[] rows)
    {
        var group = new SplitExportGroup("B", SplitsLayout.Scored, null, null, [], hasPoints, false, rows);
        var doc = new SplitExportDocument("T", "", "", "", "", [group], Labels());
        return Encoding.UTF8.GetString(new HtmlSplitWriter().Write(doc));
    }

    // Every label a plain placeholder, the switch caption the real Ukrainian one.
    private static SplitExportLabels Labels()
    {
        var ctor = typeof(SplitExportLabels).GetConstructors().Single(c => c.GetParameters().Length > 1);
        var args = ctor.GetParameters()
            .Select(p => (object)(p.Name == nameof(SplitExportLabels.ShowExtraControls) ? "Показати КП поза дистанцією" : "x"))
            .ToArray();
        return (SplitExportLabels)ctor.Invoke(args);
    }
}
