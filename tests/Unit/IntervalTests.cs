using Archive.Domain;

namespace Unit;

public class IntervalTests
{
    [Fact]
    public void 역전된_구간은_예외를_던진다()
    {
        Assert.Throws<ArgumentException>(() => new Interval(100, 50));
    }

    [Fact]
    public void 빈_구간은_허용되고_길이가_0이다()
    {
        var i = new Interval(5, 5);
        Assert.True(i.IsEmpty);
        Assert.Equal(0, i.LengthUs);
    }

    [Fact]
    public void 맞닿는_경계는_겹침이_아니다()
    {
        var a = new Interval(0, 100);
        var b = new Interval(100, 200);
        Assert.False(a.Overlaps(b));
        Assert.True(a.MergedWith(b) is not null); // 병합은 가능
    }

    [Fact]
    public void 떨어진_구간은_병합되지_않는다()
    {
        var a = new Interval(0, 100);
        var b = new Interval(200, 300);
        Assert.Null(a.MergedWith(b));
    }

    [Fact]
    public void 포함_판정_및_길이()
    {
        var a = new Interval(0, 1_000_000);
        var b = new Interval(250_000, 500_000);
        Assert.True(a.Contains(b));
        Assert.False(b.Contains(a));
        Assert.Equal(250_000, b.LengthUs);
    }
}
