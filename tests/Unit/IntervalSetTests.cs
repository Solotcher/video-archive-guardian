using Archive.Domain;

namespace Unit;

public class IntervalSetTests
{
    [Fact]
    public void 겹치는_구간은_병합되고_총길이가_중복합산되지_않는다()
    {
        var set = IntervalSet.From([new Interval(0, 100), new Interval(50, 150)]);
        var single = Assert.Single(set.Intervals);
        Assert.Equal((0, 150), (single.StartUs, single.EndUs));
        Assert.Equal(150, set.TotalLengthUs);
    }

    [Fact]
    public void 인접한_구간도_하나로_병합된다()
    {
        var set = IntervalSet.From([new Interval(0, 100), new Interval(100, 200)]);
        Assert.Single(set.Intervals);
    }

    [Fact]
    public void 차집합은_겹치는_부분을_제거한다()
    {
        var a = IntervalSet.From([new Interval(0, 300)]);
        var b = IntervalSet.From([new Interval(100, 200)]);
        var diff = a.Difference(b);
        Assert.Equal(2, diff.Intervals.Count);
        Assert.Equal(200, diff.TotalLengthUs);
        Assert.Equal((0, 100), (diff.Intervals[0].StartUs, diff.Intervals[0].EndUs));
        Assert.Equal((200, 300), (diff.Intervals[1].StartUs, diff.Intervals[1].EndUs));
    }

    [Fact]
    public void INV01_전체에서_검증된_구간을_빼면_Unknown_구간이_남는다()
    {
        // 전체 0~300us, 검증 100~200us → Unknown은 0~100, 200~300 (0초 반올림 아님)
        var total = new Interval(0, 300);
        var verified = IntervalSet.From([new Interval(100, 200)]);
        var unknown = IntervalSet.From([total]).Difference(verified);
        Assert.Equal(200, unknown.TotalLengthUs);
        Assert.Equal(2, unknown.Intervals.Count);
    }

    [Fact]
    public void 커버리지_비율은_total_길이_기준이다()
    {
        var total = new Interval(0, 1000);
        var set = IntervalSet.From([new Interval(0, 250), new Interval(500, 750)]);
        Assert.Equal(0.5, set.CoverageRatioWithin(total));
    }

    [Fact]
    public void total이_빈_범위면_커버리지는_0이_아니라_측정불가_null이다()
    {
        var set = IntervalSet.From([new Interval(0, 10)]);
        Assert.Null(set.CoverageRatioWithin(new Interval(5, 5)));
    }

    [Fact]
    public void 집합_합집합은_중복을_제거한다()
    {
        var a = IntervalSet.From([new Interval(0, 100)]);
        var b = IntervalSet.From([new Interval(50, 150)]);
        var u = a.Union(b);
        Assert.Single(u.Intervals);
        Assert.Equal(150, u.TotalLengthUs);
    }
}
