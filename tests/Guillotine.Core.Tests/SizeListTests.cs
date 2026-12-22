using Guillotine.Core;

namespace Guillotine.Core.Tests;

public class SizeListTests
{
    [Fact]
    public void Without_used_sizes_only_standard_ones_are_listed()
    {
        var list = SizeList.Build(new Dictionary<string, int>());

        Assert.Equal(SizeList.Standard, list.Select(o => o.Size));
        Assert.All(list, o => Assert.Equal(SizeList.StandardGroup, o.Group));
    }

    [Fact]
    public void Used_sizes_come_first_by_use_then_by_size()
    {
        var list = SizeList.Build(new Dictionary<string, int>
        {
            ["2494x1403"] = 2,
            ["1000x900"] = 2,
            ["1000x800"] = 2,
            ["2560x1440"] = 9,
        });

        Assert.Equal(["2560x1440", "1000x800", "1000x900", "2494x1403"],
            list.Where(o => o.Group == SizeList.UsedGroup).Select(o => o.Size.ToString()));
        Assert.Equal(SizeList.UsedGroup, list[3].Group);
        Assert.Equal(SizeList.StandardGroup, list[4].Group);
    }

    [Fact]
    public void A_used_standard_size_is_listed_once()
    {
        var list = SizeList.Build(new Dictionary<string, int> { ["2560x1440"] = 1 });

        Assert.Equal(SizeList.Standard.Count, list.Count);
        Assert.Equal(SizeList.UsedGroup, Assert.Single(list, o => o.Size == new PixelSize(2560, 1440)).Group);
    }

    [Fact]
    public void Record_adds_a_new_size_and_counts_a_known_one()
    {
        var used = SizeList.Record(new Dictionary<string, int>(), new PixelSize(2494, 1403));
        used = SizeList.Record(used, new PixelSize(2494, 1403));
        used = SizeList.Record(used, new PixelSize(800, 600));

        Assert.Equal(new Dictionary<string, int> { ["2494x1403"] = 2, ["800x600"] = 1 }, used);
    }

    [Fact]
    public void Different_spellings_of_a_size_count_together()
    {
        var used = SizeList.Record(new Dictionary<string, int> { ["800X600"] = 2, ["800*600"] = 3 }, new PixelSize(800, 600));

        Assert.Equal(new Dictionary<string, int> { ["800x600"] = 6 }, used);
    }
}
