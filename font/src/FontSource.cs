using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;

namespace ArtFont;

internal sealed record FontSource(string Name, Uri Location, string Example)
{
    public GlyphTypeface Load()
    {
        if (Location.IsFile && !File.Exists(Location.LocalPath))
            throw new FileNotFoundException("找不到已选的字体文件。", Location.LocalPath);
        return ReadFace(Location);
    }

    public static FontSource[] FromFile(string path, CancellationToken token)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".ttf" or ".otf" or ".ttc"))
            throw new InvalidDataException("请选择 TTF、OTF 或 TTC 字体文件。");

        var count = 1;
        var collection = false;
        using (var file = File.OpenRead(path))
        {
            Span<byte> header = stackalloc byte[12];
            file.ReadExactly(header);
            if (header[..4].SequenceEqual("ttcf"u8))
            {
                var faces = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
                if (faces == 0 || faces > (file.Length - header.Length) / 4 || faces > 4096)
                    throw new InvalidDataException("字体集合的字样目录无效。");
                count = (int)faces;
                collection = true;
            }
            else if (extension == ".ttc")
                throw new InvalidDataException("该文件不是有效的 TTC 字体集合。");
        }

        var location = LocalFontFile.Snapshot(path, extension, token);
        var results = new FontSource[count];
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            var face = collection ? new UriBuilder(location) { Fragment = index.ToString(CultureInfo.InvariantCulture) }.Uri : location;
            results[index] = Describe(ReadFace(face));
        }
        return results;
    }

    private static GlyphTypeface ReadFace(Uri location)
    {
        try { return new GlyphTypeface(location); }
        catch (NullReferenceException error)
        {
            // DirectWrite can open the file but fail to resolve a matching face in WPF.
            throw new InvalidDataException("字体文件中的字样无法读取。", error);
        }
    }

    public static FontSource[] FromFamily(FontFamily family, CancellationToken token)
    {
        var faces = new List<FontSource>();
        foreach (var typeface in family.GetTypefaces())
        {
            token.ThrowIfCancellationRequested();
            if (typeface.TryGetGlyphTypeface(out var face) && face.StyleSimulations == StyleSimulations.None &&
                faces.All(item => !string.Equals(item.Location.AbsoluteUri, face.FontUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                faces.Add(Describe(face));
        }
        return faces.ToArray();
    }

    private static FontSource Describe(GlyphTypeface face)
    {
        var name = $"{LocalName(face.FamilyNames)} {LocalName(face.FaceNames)}".Trim();
        name = string.Concat(name.Where(character => character != '"' && !char.IsControl(character))).Trim();
        if (name.Length > 70)
            name = name[..(char.IsHighSurrogate(name[69]) ? 69 : 70)].Trim();
        return new FontSource(name.Length == 0 ? "自定义字体" : name, face.FontUri, "字体 ABC 0123");
    }

    internal static string LocalName(IDictionary<CultureInfo, string> names) =>
        names.TryGetValue(CultureInfo.CurrentUICulture, out var local) ? local :
        names.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out var english) ? english : names.Values.FirstOrDefault() ?? "";

    public static Task<T> OnFontThread<T>(Func<T> action, CancellationToken token)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                result.SetResult(action());
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { result.SetCanceled(token); }
            catch (Exception error) { result.SetException(error); }
        }) { IsBackground = true, Name = "ArtFont font worker" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }
}

internal static class LocalFontFile
{
    private const string Prefix = "ArtFont-typeface-";
    private static readonly Lazy<bool> StaleFilesChecked = new(() =>
    {
        CleanStale();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanStale(includeCurrent: true);
        return true;
    });

    public static Uri Snapshot(string path, string extension, CancellationToken token)
    {
        _ = StaleFilesChecked.Value;
        token.ThrowIfCancellationRequested();
        var directory = Path.Combine(Path.GetTempPath(), $"{Prefix}{Environment.ProcessId}-{Guid.NewGuid():N}");
        var staged = Path.Combine(directory, "face" + extension);
        Directory.CreateDirectory(directory);
        try
        {
            // WPF caches a font collection for each directory, and can keep its input
            // file mapped. An isolated copy avoids stale collections and leaves the original free.
            using var input = File.OpenRead(path);
            using var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            token.ThrowIfCancellationRequested();
            return new Uri(staged);
        }
        catch
        {
            TryRemove(directory);
            throw;
        }
    }

    private static void CleanStale(bool includeCurrent = false)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(Path.GetTempPath(), Prefix + "*"))
            {
                var tail = Path.GetFileName(directory)[Prefix.Length..].Split('-', 2);
                if (tail.Length == 2 && int.TryParse(tail[0], out var owner) && Guid.TryParseExact(tail[1], "N", out _) &&
                    (owner == Environment.ProcessId ? includeCurrent : !IsRunning(owner)))
                    TryRemove(directory);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    private static void TryRemove(string directory)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return;
            foreach (var extension in new[] { ".ttf", ".otf", ".ttc" })
                File.Delete(Path.Combine(directory, "face" + extension));
            Directory.Delete(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

internal static class CharacterFile
{
    private const int MaxBytes = 4 * 1024 * 1024;

    public static string Read(string path, bool gb18030, CancellationToken token)
    {
        if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 TXT 文字库。");
        using var file = File.OpenRead(path);
        if (file.Length > MaxBytes)
            throw new InvalidDataException("文字库超过 4 MB，请拆分后导入。");
        var data = new byte[(int)file.Length];
        file.ReadExactly(data);
        token.ThrowIfCancellationRequested();
        ReadOnlySpan<byte> text = data;
        Encoding encoding = new UTF8Encoding(false, true);
        if (text.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            text = text[3..];
        else if (text.StartsWith(new byte[] { 0xFF, 0xFE }))
        {
            encoding = new UnicodeEncoding(false, false, true);
            text = text[2..];
        }
        else if (text.StartsWith(new byte[] { 0xFE, 0xFF }))
        {
            encoding = new UnicodeEncoding(true, false, true);
            text = text[2..];
        }
        else if (gb18030)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            encoding = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }

        string decoded;
        try { decoded = encoding.GetString(text); }
        catch (DecoderFallbackException) when (!gb18030 && text.Length == data.Length) { throw; }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("文字库包含无效的编码字节。", error);
        }
        var seen = new HashSet<Rune>();
        var characters = new StringBuilder();
        Span<char> character = stackalloc char[2];
        foreach (var rune in decoded.EnumerateRunes())
        {
            token.ThrowIfCancellationRequested();
            if (rune.Value is not ('\r' or '\n' or '\t') && seen.Add(rune))
                characters.Append(character[..rune.EncodeToUtf16(character)]);
        }
        if (characters.Length == 0)
            throw new InvalidDataException("文字库里没有可导入的字符。");
        return characters.ToString();
    }
}
