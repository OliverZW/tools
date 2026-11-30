using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;

namespace AtlasEditor;

internal static class Verification
{
    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var source = new byte[7 * 9 * 4];
        for (var y = 1; y < 4; y++)
        {
            for (var x = 2; x < 6; x++)
            {
                var index = 4 * (y * 7 + x);
                source[index] = (byte)(x * 35);
                source[index + 1] = (byte)(y * 70);
                source[index + 2] = (byte)(255 - x * 30);
                source[index + 3] = (byte)(x == 2 && y == 1 ? 128 : 255);
            }
        }
        var pattern = Pixels.Create("奇数边界", Pixels.Bitmap(7, 9, source));
        var blank = Pixels.Create("transparent", Pixels.Bitmap(6, 8, new byte[6 * 8 * 4]));
        Check(pattern.Bounds == new Area(2, 1, 4, 3), "asymmetric alpha trim");
        Check(blank.Bounds == new Area(2, 3, 1, 1), "transparent frame");
        var packed = new AtlasProject("verify", new PackSettings(64, 64),
            [
                pattern with { Name = "asymmetric", Position = new Placement(1, 3, 3, Locked: true) },
                pattern with { Name = "rotated", Id = Guid.NewGuid(), Position = new Placement(1, 12, 5, true, true) },
                blank with { Position = new Placement(2, 5, 5) }
            ]);
        var page = Packing.GetPages(packed)[0];
        var pageBitmap = CocosAtlas.Render(page, 1, default);
        var rgb = Pixels.Read(pageBitmap);
        Check(Pixel(rgb, page.Width, 3, 3).SequenceEqual(Pixel(source, 7, 2, 1)), "semialpha preserved");
        Check(Pixel(rgb, page.Width, 2, 2).SequenceEqual(Pixel(source, 7, 2, 1)), "outer corner extruded");
        Check(Pixel(rgb, page.Width, 12, 5).SequenceEqual(Pixel(source, 7, 2, 3)), "clockwise placement");

        var assets = Path.Combine(directory, "atlas");
        CocosAtlas.Export(assets, packed, null, default);
        var first = Path.Combine(assets, "verify_001.plist");
        var second = Path.Combine(assets, "verify_002.plist");
        var plist = File.ReadAllText(first);
        Check(plist.Contains("{0.5,2}"), "fractional plist offset");
        Check(plist.Contains("{{12,5},{4,3}}"), "logical rotated extent");
        foreach (var sprite in CocosAtlas.Read(first, default).Sprites)
        {
            Check(sprite.Bounds == pattern.Bounds && Pixels.Read(sprite.Image).SequenceEqual(source), "lossless Cocos round trip");
        }
        var empty = CocosAtlas.Read(second, default).Sprites.Single();
        Check(empty.Width == blank.Width && empty.Height == blank.Height && empty.Bounds == blank.Bounds, "transparent geometry round trip");
        var importedAtlas = SourceFiles.Import([assets], null, default);
        Check(importedAtlas.Failures.Length == 0 && importedAtlas.Sprites.Length == 3, "folder import avoids duplicate atlas textures");
        var repeatedAtlas = SourceFiles.Import([assets], null, default, importedAtlas.Sprites);
        Check(repeatedAtlas.Failures.Length == 0 && repeatedAtlas.Sprites.Length == 0 && repeatedAtlas.SkippedDuplicates == 3,
            "reimport skips identical named atlas frames while the first import keeps distinct frame names");

        var meta = first + ".meta";
        File.WriteAllText(meta, "keep");
        CocosAtlas.Export(assets, packed, null, default);
        Check(File.ReadAllText(meta) == "keep", "kept Cocos meta");
        File.Delete(meta);
        Check(CocosAtlas.Read(first, default).Sprites.Length == 2, "replaced complete atlas batch");

        var onePage = Path.Combine(directory, "single");
        CocosAtlas.Export(onePage, packed with { Name = "single", Sprites = packed.Sprites[..2] }, null, default);
        var changed = packed.Sprites[1] with { Position = packed.Sprites[1].Position! with { X = 13 } };
        CocosAtlas.Export(Path.Combine(directory, "repacked"), packed with
        {
            Sprites = [packed.Sprites[0], changed, packed.Sprites[2]]
        }, null, default);
        var original = Path.Combine(directory, "pattern.png");
        using (var stream = File.Create(original))
            Pixels.WritePng(pattern.Image, stream);
        var reloaded = Pixels.Load(original);
        Check(Pixels.Read(reloaded).SequenceEqual(source), "PNG load and round trip");
        var renamedCopy = Path.Combine(directory, "pattern_copy.png");
        File.Copy(original, renamedCopy, true);
        var otherDirectory = Directory.CreateDirectory(Path.Combine(directory, "other-image"));
        var sameName = Path.Combine(otherDirectory.FullName, "pattern.png");
        var changedPixel = source.ToArray();
        changedPixel[4 * (7 + 2)]++;
        using (var stream = File.Create(sameName))
            Pixels.WritePng(Pixels.Bitmap(7, 9, changedPixel), stream);
        var batch = SourceFiles.Import([original, renamedCopy, sameName], null, default);
        Check(batch.Failures.Length == 0 && batch.SkippedDuplicates == 1 && batch.Sprites.Length == 2 &&
            batch.Sprites.All(sprite => sprite.Name == "pattern") &&
            batch.Sprites.Any(sprite => Pixels.Read(sprite.Image).SequenceEqual(source)) &&
            batch.Sprites.Any(sprite => Pixels.Read(sprite.Image).SequenceEqual(changedPixel)),
            "one batch skips renamed copies and keeps same-name images with different pixels");
        Check(Slices.Automatic(reloaded, default).SequenceEqual([pattern.Bounds]), "automatic alpha segmentation");
        var sliced = Slices.CreateSprites(reloaded, [pattern.Bounds], "slice", default).Single();
        Check(sliced is { Name: "slice_001" } && sliced.Width == pattern.Bounds.W && sliced.Height == pattern.Bounds.H &&
            Pixels.Read(sliced.Image).SequenceEqual(Pixels.Read(reloaded, pattern.Bounds)), "stored slice preserves the crop pixels");
        VerifySliceExport(directory, reloaded);

        var portableInput = Path.Combine(directory, "portable-source.png");
        File.Copy(original, portableInput);
        var detached = SourceFiles.Import([portableInput], null, default).Sprites.Single();
        File.Delete(portableInput);
        var portableArchive = Path.Combine(directory, "detached.atlasproj");
        var detachedProject = new AtlasProject("detached", new PackSettings(), [detached]);
        ProjectFiles.Save(portableArchive, detachedProject, default);
        var openedLibrary = ProjectFiles.OpenLibrary(portableArchive, default);
        var reopenedAsset = openedLibrary.Folders.Single().Atlas.Sprites.Single();
        var reopenedAgain = ProjectFiles.OpenLibrary(portableArchive, default, openedLibrary).Folders.Single().Atlas.Sprites.Single();
        Check(ReferenceEquals(reopenedAgain.Asset, reopenedAsset.Asset), "reopening identical PNG data shares the existing source");
        var modified = detached with { Image = Pixels.Bitmap(7, 9, changedPixel) };
        ProjectFiles.Save(portableArchive, detachedProject with { Sprites = [modified] }, default);
        var changedAsset = ProjectFiles.OpenLibrary(portableArchive, default, openedLibrary).Folders.Single().Atlas.Sprites.Single();
        File.Delete(portableArchive);
        SpriteImage.ClearDecodedCache();
        Check(Pixels.Read(detached.Image).SequenceEqual(source) && Pixels.Read(reopenedAsset.Image).SequenceEqual(source) &&
            Pixels.Read(changedAsset.Image).SequenceEqual(changedPixel),
            "owned PNG sources survive file deletion and distinguish changed project images with the same ID");

        var wide = Pixels.Create("wide", Pixels.Bitmap(256, 1, Enumerable.Repeat((byte)255, 256 * 4).ToArray()));
        Check(wide.Asset.Thumbnail is { PixelWidth: 64, PixelHeight: 1 }, "downsampled previews keep one-pixel edges");

        var many = new AtlasProject("many", new PackSettings(128, 128), Enumerable.Range(0, 420)
            .Select(i => pattern with
            {
                Name = $"sprite_{i:000}", Id = Guid.NewGuid(), Trim = TrimMode.Manual,
                Manual = new Area(0, 0, 3 + i % 5, 4 + i % 6)
            }).ToArray());
        many = Packing.Pack(many, null, default);
        Check(Packing.GetPages(many).Length > 1 && Packing.Validate(many).Length == 0, "valid automatic pagination");
        var twice = Packing.Pack(many, null, default);
        Check(twice.Sprites.Select(sprite => sprite.Position).SequenceEqual(many.Sprites.Select(sprite => sprite.Position)), "stable repeated packing");
        var pinned = many.Sprites[0] with { Position = many.Sprites[0].Position! with { X = -1, Locked = true } };
        var pinnedProject = Packing.Pack(many with { Sprites = [pinned, .. many.Sprites[1..]] }, null, default);
        Check(pinnedProject.Sprites[0].Position is { X: >= 0, Locked: false }, "automatic packing replaces invalid legacy lock");
        var valid = pinnedProject.Sprites[0];
        var collided = pinnedProject with { Sprites = [valid, valid with { Id = Guid.NewGuid(), Name = "collision" }] };
        Check(Packing.Validate(collided).Select(issue => issue.SpriteId).Distinct().Count() == 2, "both overlapping sprites flagged");
        var skinny = new AtlasProject("rotation", new PackSettings(16, 32, Gap: 0, Margin: 0, Extrude: 0, Rotate: true),
            [Pixels.Create("horizontal", Pixels.Bitmap(30, 6, Enumerable.Repeat((byte)255, 30 * 6 * 4).ToArray()))]);
        Check(Packing.Pack(skinny, null, default).Sprites[0].Position?.Rotated == true, "automatic rotation to fit");
        var oldRotated = skinny with
        {
            Settings = skinny.Settings with { MaxWidth = 32, Rotate = false },
            Sprites = [skinny.Sprites[0] with { Position = new Placement(1, 0, 0, Rotated: true) }]
        };
        Check(Packing.Validate(oldRotated).Length == 0 &&
            Packing.Pack(oldRotated, null, default).Sprites[0].Position?.Rotated == false,
            "legacy rotated output remains valid, while explicit packing follows the current rotation setting");

        var savePath = Path.Combine(directory, "sample.atlasproj");
        ProjectFiles.Save(savePath, packed, default);
        var movedDirectory = Path.Combine(directory, "moved");
        Directory.CreateDirectory(movedDirectory);
        var moved = Path.Combine(movedDirectory, "sample.atlasproj");
        File.Copy(savePath, moved, true);
        var reOpened = ProjectFiles.Open(moved, default);
        Check(reOpened.Settings == packed.Settings && reOpened.Sprites[1].Position == packed.Sprites[1].Position &&
            Pixels.Read(reOpened.Sprites[0].Image).SequenceEqual(source), "portable project");
        TestLegacyLayout(directory, pattern);
        TestPageShapes();
        TestRollback(directory);
        File.WriteAllText(Path.Combine(directory, "verification-passed.txt"), "All atlas regression checks passed.");
    }

    private static void TestLegacyLayout(string directory, Sprite source)
    {
        var locked = source with { Name = "locked", Trim = TrimMode.None, Position = new Placement(1, 3, 3, Locked: true) };
        var unlocked = locked with { Id = Guid.NewGuid(), Name = "placed", Position = new Placement(1, 43, 43) };
        var pending = unlocked with { Id = Guid.NewGuid(), Name = "pending", Position = null };
        var original = new AtlasProject("legacy", new PackSettings(64, 64, PowerOfTwo: true, Square: true, Rotate: false), [locked, unlocked, pending]);
        var path = Path.Combine(directory, "legacy-compact.atlasproj");
        ProjectFiles.Save(path, original, default);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var manifest = zip.GetEntry("project.json")!;
            JsonNode json;
            using (var stream = manifest.Open())
                json = JsonNode.Parse(stream)!;
            json["Settings"]!["Compact"] = true;
            manifest.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("project.json").Open());
            writer.Write(json.ToJsonString());
        }
        var opened = ProjectFiles.Open(path, default);
        var page = Packing.GetPages(opened).Single();
        Check(opened.Settings == original.Settings && opened.Sprites.All(sprite => sprite.Trim == TrimMode.None) &&
            opened.Sprites[0].Position == locked.Position && opened.Sprites[1].Position == unlocked.Position &&
            opened.Sprites[2].Position is null && page.Width == 64 && page.Height == 64,
            "legacy files retain both dimension constraints and saved sprite positions");
    }

    private static void TestPageShapes()
    {
        var sprite = Pixels.Create("rectangle", Pixels.Bitmap(294, 174, Enumerable.Repeat((byte)255, 294 * 174 * 4).ToArray()));
        foreach (var (pot, square, width, height) in new[]
                 { (false, false, 300, 180), (true, false, 512, 256), (false, true, 300, 300), (true, true, 512, 512) })
        {
            var settings = new PackSettings(1000, 700, PowerOfTwo: pot, Square: square, Rotate: false);
            var project = new AtlasProject("shape", settings, [sprite]);
            var page = Packing.GetPages(Packing.Pack(project, null, default)).Single();
            Check(page.Width == width && page.Height == height && page.Sprites[0].Position == new Placement(1, 3, 3),
                "page shape constraints compose within non-power-of-two maximums");
        }
        var capped = new AtlasProject("capped", new PackSettings(500, 700, PowerOfTwo: true, Square: true),
            [sprite with { Position = new Placement(1, 3, 3) }]);
        Check(Packing.Validate(capped).Length > 0 && capped.Settings.WidthLimit == 256 && capped.Settings.HeightLimit == 256,
            "a square power-of-two page respects both maximum edges");
    }

    private static void TestRollback(string directory)
    {
        var outputs = Path.Combine(directory, "rollback");
        Directory.CreateDirectory(outputs);
        var first = Path.Combine(outputs, "first");
        File.WriteAllText(first, "original");
        Directory.CreateDirectory(Path.Combine(outputs, "blocked"));
        try
        {
            FileBatch.Write(outputs, ["first", "blocked"], (staging, _) =>
            {
                File.WriteAllText(Path.Combine(staging, "first"), "updated");
                File.WriteAllText(Path.Combine(staging, "blocked"), "updated");
            }, default);
            throw new InvalidDataException("expected commit failure");
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            Check(File.ReadAllText(first) == "original", "transactional rollback");
        }
    }

    private static ReadOnlySpan<byte> Pixel(byte[] data, int width, int x, int y) =>
        data.AsSpan(4 * (y * width + x), 4);

    private static void VerifySliceExport(string directory, BitmapSource image)
    {
        Area[] regions = [new(1, 0, 4, 4), new(2, 2, 2, 2), new(3, 2, 4, 5)];
        const string prefix = "切片";
        var noOverwrites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = Slices.PrepareExport(regions, prefix, null);
        Check(all.Select(item => item.FileName).SequenceEqual(["切片_001.png", "切片_002.png", "切片_003.png"]),
            "all slices use their current list numbers");
        var allDirectory = Path.Combine(directory, "slices-all");
        Slices.Export(image, allDirectory, all, noOverwrites, null, default);
        Check(Directory.GetFileSystemEntries(allDirectory).Length == regions.Length, "only the exported slice PNGs remain");
        foreach (var item in all)
        {
            var png = Pixels.Load(Path.Combine(allDirectory, item.FileName));
            Check(png.PixelWidth == item.Area.W && png.PixelHeight == item.Area.H &&
                Pixels.Read(png).SequenceEqual(Pixels.Read(image, item.Area)),
                "slice PNG preserves the exact crop size, transparent edges and semitransparent pixels");
        }

        var selected = Slices.PrepareExport(regions, prefix, [2, 0]);
        var selectionDirectory = Path.Combine(directory, "slices-selected");
        Slices.Export(image, selectionDirectory, selected, noOverwrites, null, default);
        Check(selected.Select(item => item.FileName).SequenceEqual(["切片_001.png", "切片_003.png"]) &&
            Directory.GetFiles(selectionDirectory).Length == 2 && !File.Exists(Path.Combine(selectionDirectory, all[1].FileName)),
            "selected slices keep their list numbers and omit unselected images");

        foreach (var invalid in new[] { "", "../bad", "bad:name", "CON.example", new string('a', 252) })
        {
            try
            {
                Slices.PrepareExport(regions, invalid, null);
                Check(false, "invalid slice PNG name rejected");
            }
            catch (InvalidDataException) { }
        }

        var conflict = Path.Combine(directory, "slices-conflict");
        Directory.CreateDirectory(conflict);
        var first = Path.Combine(conflict, all[0].FileName);
        var last = Path.Combine(conflict, all[2].FileName);
        File.WriteAllText(first, "original first file");
        File.WriteAllText(last, "late conflict");
        var confirmed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { all[0].FileName };
        try
        {
            Slices.Export(image, conflict, all, confirmed, null, default);
            Check(false, "unconfirmed slice overwrite rejected");
        }
        catch (IOException)
        {
            Check(File.ReadAllText(first) == "original first file" && File.ReadAllText(last) == "late conflict" &&
                !File.Exists(Path.Combine(conflict, all[1].FileName)), "a late conflict rolls back earlier slice writes");
        }

        confirmed.Add(all[2].FileName);
        using var cancellation = new CancellationTokenSource();
        try
        {
            Slices.Export(image, conflict, all, confirmed, new CancelAfterFirstSlice(cancellation), cancellation.Token);
            Check(false, "slice export can be canceled while encoding");
        }
        catch (OperationCanceledException)
        {
            Check(File.ReadAllText(first) == "original first file" && File.ReadAllText(last) == "late conflict" &&
                Directory.GetFileSystemEntries(conflict).Length == 2, "cancellation preserves the destination");
        }
        Slices.Export(image, conflict, all, confirmed, null, default);
        Check(Pixels.Read(Pixels.Load(last)).SequenceEqual(Pixels.Read(image, all[2].Area)),
            "confirming the conflict replaces the approved PNG");
    }

    private sealed class CancelAfterFirstSlice(CancellationTokenSource cancellation) : IProgress<WorkProgress>
    {
        public void Report(WorkProgress value)
        {
            if (value.Done == 1)
                cancellation.Cancel();
        }
    }

    private static void Check(bool passed, string description)
    {
        if (!passed)
            throw new InvalidOperationException($"Verification failed: {description}.");
    }
}
