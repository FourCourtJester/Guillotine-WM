namespace Guillotine.Core;

/// <summary>A size offered in the size list, and the heading it is listed under.</summary>
public sealed record SizeOption(PixelSize Size, string Group)
{
    public string Label => Size.Label;

    /// <summary>The label, because screen readers read out an item's text.</summary>
    public override string ToString() => Label;
}

/// <summary>The sizes to choose from: the ones the user has applied, most used first, then the other standard ones.</summary>
public static class SizeList
{
    public const string UsedGroup = "Your sizes";
    public const string StandardGroup = "Standard sizes";

    /// <summary>Common 16:9 sizes, then ultrawide and super-ultrawide ones.</summary>
    public static readonly IReadOnlyList<PixelSize> Standard =
    [
        new(1280, 720),
        new(1600, 900),
        new(1920, 1080),
        new(2560, 1440),
        new(3840, 2160),
        new(2560, 1080),
        new(3440, 1440),
        new(3840, 1080),
        new(3840, 1440),
        new(5120, 1440),
    ];

    /// <summary>Builds the list from how often each size was applied. A used standard size is listed once, under the used ones.</summary>
    public static IReadOnlyList<SizeOption> Build(IReadOnlyDictionary<string, int> usedSizes)
    {
        var used = Counts(usedSizes);
        return
        [
            .. used.OrderByDescending(u => u.Value).ThenBy(u => u.Key.Width).ThenBy(u => u.Key.Height)
                   .Select(u => new SizeOption(u.Key, UsedGroup)),
            .. Standard.Where(s => !used.ContainsKey(s)).Select(s => new SizeOption(s, StandardGroup)),
        ];
    }

    /// <summary>Sizes offered as badges while the user has applied fewer than that.</summary>
    private static readonly PixelSize[] Popular = [new(1920, 1080), new(2560, 1440), new(3840, 1440)];

    /// <summary>How many sizes to offer as badges, next to the window's current one.</summary>
    public const int QuickCount = 3;

    /// <summary>The sizes to offer as badges: the most used ones, topped up with popular ones, without the window's current size.</summary>
    public static IReadOnlyList<PixelSize> Quick(IReadOnlyDictionary<string, int> usedSizes, PixelSize? current) =>
        Build(usedSizes).Where(o => o.Group == UsedGroup).Select(o => o.Size)
            .Concat(Popular)
            .Distinct()
            .Where(s => s != current)
            .Take(QuickCount)
            .ToList();

    /// <summary>The counts with one more use of <paramref name="size"/>.</summary>
    public static Dictionary<string, int> Record(IReadOnlyDictionary<string, int> usedSizes, PixelSize size)
    {
        var used = Counts(usedSizes);
        used[size] = used.GetValueOrDefault(size) + 1;
        return used.ToDictionary(u => u.Key.ToString(), u => u.Value);
    }

    // Settings may spell a size in more than one way ("2560x1440", "2560X1440").
    private static Dictionary<PixelSize, int> Counts(IReadOnlyDictionary<string, int> usedSizes) =>
        usedSizes.GroupBy(u => PixelSize.Parse(u.Key)).ToDictionary(g => g.Key, g => g.Sum(u => u.Value));
}
