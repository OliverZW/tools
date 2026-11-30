using System.IO;

namespace AtlasEditor;

public static class Packing
{
    public const int MaxPages = 999;

    internal static Area TextureBounds(Sprite sprite) => sprite.Trim == TrimMode.None ? sprite.Opaque : sprite.Bounds;

    private static AtlasProject TextureLayout(AtlasProject project) => !project.Sprites.Any(sprite => sprite.Trim == TrimMode.None) ? project : project with
    {
        Sprites = project.Sprites.Select(sprite => sprite.Trim == TrimMode.None
            ? sprite with { Trim = TrimMode.Auto } : sprite).ToArray()
    };

    public static AtlasProject Pack(AtlasProject project, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        project.Settings.Validate();
        var packed = PackTextureLayout(TextureLayout(project), progress, token);
        return project with
        {
            Sprites = project.Sprites.Zip(packed.Sprites, (sprite, frame) => sprite with { Position = frame.Position }).ToArray()
        };
    }

    private static AtlasProject PackTextureLayout(AtlasProject layout, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        var reuseLayout = layout.Sprites.All(sprite => sprite.Position is { Locked: false } position &&
            (layout.Settings.Rotate || !position.Rotated));
        var existing = reuseLayout && Validate(layout).Length == 0 ? GetPages(layout) : [];
        try
        {
            var repacked = PackLayout(layout, progress, token);
            var pages = GetPages(repacked);
            return existing.Length > 0 && Score(existing).CompareTo(Score(pages)) <= 0 ? layout : repacked;
        }
        catch (InvalidDataException) when (existing.Length > 0)
        {
            return layout;
        }
    }

    private static long TotalArea(AtlasPage[] pages) => pages.Sum(page => (long)page.Width * page.Height);

    private static AtlasProject PackLayout(AtlasProject project, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        var best = PackAtSize(project, progress, token);
        var pages = GetPages(best);
        if (pages.Length == 0)
            return best;
        var score = Score(pages);
        var settings = project.Settings;
        var visited = new HashSet<(int, int)> { (settings.WidthLimit, settings.HeightLimit) };
        var tries = 0;
        while (tries < 7)
        {
            var width = pages.Max(page => page.Width);
            var height = pages.Max(page => page.Height);
            var halfWidth = Smaller(width, settings.PowerOfTwo);
            var halfHeight = Smaller(height, settings.PowerOfTwo);
            var options = new[]
            {
                (halfWidth, height), (width, halfHeight), (halfWidth, halfHeight),
                (halfWidth, Math.Min(settings.HeightLimit, height * 2)),
                (Math.Min(settings.WidthLimit, width * 2), halfHeight)
            };
            var improved = false;
            foreach (var (w, h) in options)
            {
                token.ThrowIfCancellationRequested();
                var candidateSize = settings.Square ? (Math.Min(w, h), Math.Min(w, h)) : (w, h);
                if (!visited.Add(candidateSize))
                    continue;
                if (++tries > 7)
                    break;

                progress?.Report(new WorkProgress(0, 0, $"正在优化页面尺寸 {candidateSize.Item1}×{candidateSize.Item2}…"));
                var trialSettings = settings with { MaxWidth = candidateSize.Item1, MaxHeight = candidateSize.Item2 };
                try
                {
                    var candidate = PackAtSize(project with { Settings = trialSettings }, null, token) with { Settings = settings };
                    var candidatePages = GetPages(candidate);
                    var candidateScore = Score(candidatePages);
                    if (candidateScore.CompareTo(score) >= 0)
                        continue;
                    best = candidate;
                    pages = candidatePages;
                    score = candidateScore;
                    improved = true;
                    break;
                }
                catch (InvalidDataException)
                {
                    // A tighter page may exclude a large sprite.
                }
            }
            if (!improved)
                break;
        }
        return best;
    }

    private static (int Pages, long Area, int Edge) Score(AtlasPage[] pages) =>
        (pages.Length, TotalArea(pages), pages.Max(page => Math.Max(page.Width, page.Height)));

    private static int Smaller(int dimension, bool powerOfTwo) => Math.Max(16,
        powerOfTwo ? dimension / 2 : (int)Math.Ceiling(dimension * 0.75));

    private static AtlasProject PackAtSize(AtlasProject project, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        var settings = project.Settings;
        settings.Validate();
        var pages = new SortedDictionary<int, FreePage>();
        var placements = new Dictionary<Guid, Placement>();

        var remaining = project.Sprites
            .OrderByDescending(sprite => Math.Max(sprite.Bounds.W, sprite.Bounds.H))
            .ThenByDescending(sprite => sprite.Bounds.W * sprite.Bounds.H)
            .ThenBy(sprite => sprite.Name, StringComparer.Ordinal)
            .ThenBy(sprite => sprite.Id)
            .ToArray();
        for (var index = 0; index < remaining.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var sprite = remaining[index];
            if (index % 12 == 0)
                progress?.Report(new WorkProgress(index, remaining.Length, $"正在打包 {sprite.Name}"));

            var candidate = Find(pages, sprite, settings.Rotate);
            if (candidate is null)
            {
                if (pages.Count > 0 && !settings.Multiple)
                    throw new InvalidDataException($"单页装不下「{sprite.Name}」。请启用多页或增大尺寸。");
                var next = Enumerable.Range(1, MaxPages).FirstOrDefault(number => !pages.ContainsKey(number));
                if (next == 0)
                    throw new InvalidDataException($"页数超过 {MaxPages}。");
                var page = new FreePage(settings);
                var fit = page.Find(sprite.Bounds, settings.Rotate);
                if (fit is null)
                    throw new InvalidDataException($"「{sprite.Name}」裁剪后为 {sprite.Bounds.W}×{sprite.Bounds.H}，加上边距和外扩后放不进空页。");
                pages.Add(next, page);
                candidate = (next, fit.Value);
            }

            var (number, match) = candidate.Value;
            pages[number].Reserve(match.Box);
            placements.Add(sprite.Id, new Placement(number, match.Box.X + settings.Extrude,
                match.Box.Y + settings.Extrude, match.Rotated));
        }

        return project with
        {
            Sprites = project.Sprites.Select(sprite => sprite with { Position = placements[sprite.Id] }).ToArray()
        };
    }

    private static (int Number, Fit Match)? Find(SortedDictionary<int, FreePage> pages, Sprite sprite, bool rotate)
    {
        foreach (var (number, page) in pages)
        {
            if (page.Find(sprite.Bounds, rotate) is { } fit)
                return (number, fit);
        }
        return null;
    }

    private static Area Reserved(Area rect, PackSettings s) => new(rect.X - s.Extrude, rect.Y - s.Extrude,
        rect.W + s.Extrude * 2 + s.Gap, rect.H + s.Extrude * 2 + s.Gap);

    private static Area Usable(PackSettings s) =>
        new(s.Margin, s.Margin, s.WidthLimit - s.Margin * 2 + s.Gap, s.HeightLimit - s.Margin * 2 + s.Gap);

    public static LayoutIssue[] Validate(AtlasProject project, bool requirePlacement = true)
    {
        project = TextureLayout(project);
        var issues = new List<LayoutIssue>();
        var regions = new Dictionary<int, List<(Sprite Sprite, Area Box)>>();
        var settings = project.Settings;
        var usable = Usable(settings);
        foreach (var sprite in project.Sprites)
        {
            if (sprite.Position is not { } position)
            {
                if (requirePlacement)
                    issues.Add(new LayoutIssue(sprite.Id, $"「{sprite.Name}」尚未排版。"));
                continue;
            }

            if (position.Page < 1 || position.Page > MaxPages || position.Page > 1 && !settings.Multiple)
                issues.Add(new LayoutIssue(sprite.Id, $"「{sprite.Name}」的页码与当前设置不符。"));
            if (position.X < usable.X || position.Y < usable.Y ||
                position.X >= usable.Right || position.Y >= usable.Bottom)
            {
                issues.Add(new LayoutIssue(sprite.Id, $"「{sprite.Name}」超出页面边距。"));
                continue;
            }

            var box = Reserved(sprite.Footprint(position), settings);
            if (!usable.Contains(box))
                issues.Add(new LayoutIssue(sprite.Id, $"「{sprite.Name}」超出页面边距。"));
            if (!regions.TryGetValue(position.Page, out var existing))
                regions.Add(position.Page, existing = []);
            foreach (var (other, otherBox) in existing)
            {
                if (!box.Overlaps(otherBox))
                    continue;
                issues.Add(new LayoutIssue(sprite.Id, $"「{sprite.Name}」与「{other.Name}」重叠或间距不足。"));
                issues.Add(new LayoutIssue(other.Id, $"「{other.Name}」与「{sprite.Name}」重叠或间距不足。"));
            }
            existing.Add((sprite, box));
        }
        return issues.ToArray();
    }

    public static AtlasPage[] GetPages(AtlasProject project)
    {
        project = TextureLayout(project);
        var settings = project.Settings;
        return project.Sprites.Where(sprite => sprite.Position is not null)
            .GroupBy(sprite => sprite.Position!.Page).OrderBy(group => group.Key)
            .Select(group =>
            {
                var rects = group.Select(sprite => sprite.Footprint(sprite.Position!)).ToArray();
                var edge = settings.Margin + settings.Extrude;
                var width = (int)Math.Clamp(rects.Max(rect => (long)rect.X + rect.W) + edge, 1, settings.WidthLimit);
                var height = (int)Math.Clamp(rects.Max(rect => (long)rect.Y + rect.H) + edge, 1, settings.HeightLimit);
                if (settings.PowerOfTwo)
                {
                    width = NextPowerOfTwo(width);
                    height = NextPowerOfTwo(height);
                }
                if (settings.Square)
                    width = height = Math.Max(width, height);
                return new AtlasPage(group.Key, width, height, group.ToArray());
            }).ToArray();
    }

    private static int NextPowerOfTwo(int value) =>
        (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)value);

    private readonly record struct Fit(Area Box, bool Rotated, int ShortSide, int LongSide)
    {
        public (int, int, int, int, bool) Score => (ShortSide, LongSide, Box.Y, Box.X, Rotated);
    }

    private sealed class FreePage(PackSettings settings)
    {
        private readonly List<Area> _free = [Usable(settings)];

        public Fit? Find(Area bounds, bool rotate)
        {
            Fit? best = null;
            var extra = settings.Extrude * 2 + settings.Gap;
            foreach (var region in _free)
            {
                Consider(bounds.W + extra, bounds.H + extra, false, region);
                if (rotate && bounds.W != bounds.H)
                    Consider(bounds.H + extra, bounds.W + extra, true, region);
            }
            return best;

            void Consider(int width, int height, bool rotated, Area region)
            {
                var dx = region.W - width;
                var dy = region.H - height;
                if (dx < 0 || dy < 0)
                    return;
                var fit = new Fit(new Area(region.X, region.Y, width, height), rotated, Math.Min(dx, dy), Math.Max(dx, dy));
                if (best is null || fit.Score.CompareTo(best.Value.Score) < 0)
                    best = fit;
            }
        }

        public void Reserve(Area used)
        {
            for (var i = _free.Count - 1; i >= 0; i--)
            {
                var region = _free[i];
                if (!region.Overlaps(used))
                    continue;
                _free.RemoveAt(i);
                if (used.X > region.X)
                    _free.Add(new Area(region.X, region.Y, used.X - region.X, region.H));
                if (used.Right < region.Right)
                    _free.Add(new Area(used.Right, region.Y, region.Right - used.Right, region.H));
                if (used.Y > region.Y)
                    _free.Add(new Area(region.X, region.Y, region.W, used.Y - region.Y));
                if (used.Bottom < region.Bottom)
                    _free.Add(new Area(region.X, used.Bottom, region.W, region.Bottom - used.Bottom));
            }

            for (var i = _free.Count - 1; i >= 0; i--)
            {
                for (var j = 0; j < _free.Count; j++)
                {
                    if (i == j || !_free[j].Contains(_free[i]))
                        continue;
                    _free.RemoveAt(i);
                    break;
                }
            }
        }
    }
}
