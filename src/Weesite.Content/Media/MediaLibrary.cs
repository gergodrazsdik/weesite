using System.Security.Cryptography;
using System.Text;
using Weesite.Content.Sources;

namespace Weesite.Content.Media;

/// <summary>A stored media file.</summary>
/// <param name="Name">Its name, such as <c>1a2b3c4d5e6f-photo.jpg</c>.</param>
/// <param name="IsImage">Whether it's an image the site shows inline.</param>
/// <param name="Width">An image's width, if known.</param>
/// <param name="Height">An image's height, if known.</param>
/// <param name="IsArchived">Whether it's archived: still served, but not offered in the media picker (T-0111).</param>
/// <param name="Alt">An image's description (alt text), as given when it was uploaded (F-0139).</param>
public sealed record MediaItem(string Name, bool IsImage, int? Width = null, int? Height = null, bool IsArchived = false, string? Alt = null)
{
    /// <summary>Gets the path the site serves it at, such as <c>/media/1a2b3c4d5e6f-photo.jpg</c>.</summary>
    public string Path => MediaAddress.Of(Name);
}

/// <summary>What happened to an upload: <see cref="MediaUploaded"/> or <see cref="MediaRejected"/>.</summary>
public closed record UploadOutcome;

/// <summary>The file is stored (or was already).</summary>
/// <param name="Item">The stored file.</param>
public sealed record MediaUploaded(MediaItem Item) : UploadOutcome;

/// <summary>The file was refused; nothing was stored.</summary>
/// <param name="Reason">Why.</param>
public sealed record MediaRejected(string Reason) : UploadOutcome;

/// <summary>
/// Uploads for the editor (brief, Images and attachments): checks each file (an allowed type, a
/// size limit, and contents that match the type), stores it under a name that carries its hash,
/// runs images through <see cref="ImageProcessor"/> (metadata stripped, WebP variants), and
/// reloads, so the new file's sizes are known at once. SVG and other attachments are only ever
/// served as downloads (the media endpoint).
/// </summary>
public sealed class MediaLibrary(IMediaStore media, IContentStore content, ContentReloader reloader, ContentCatalogProvider catalog)
{
    private static readonly System.Text.Json.JsonSerializerOptions MediaJson = new(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true };

    // Images processed at once, across requests (T-0122).
    private static readonly SemaphoreSlim Processing = new(2, 2);

    private long _changes;

    /// <summary>
    /// Gets a number that grows with every change made here to which files there are or which are
    /// archived: an upload, a delete, an archive or bringing one back. Counts kept from the list
    /// (the admin's sidebar) follow it, whoever made the change: the admin, an import, an app.
    /// </summary>
    public long Changes => Interlocked.Read(ref _changes);

    /// <summary>
    /// Processes an image within the same limit as uploads, two at a time across the app, for
    /// anything else that stores images, such as an import (F-0248).
    /// </summary>
    /// <param name="name">The file's name.</param>
    /// <param name="data">Its bytes.</param>
    /// <param name="cancellationToken">Stops the wait for a turn.</param>
    /// <returns>The processed image.</returns>
    public static Task<ProcessedImage> ProcessAsync(string name, byte[] data, CancellationToken cancellationToken) =>
        InTurnAsync(() => ImageProcessor.Process(name, data), cancellationToken);

    /// <summary>
    /// Writes a checked file to a media store, the one way uploads, the import and the seeder all
    /// store one (T-0205): an image is processed within the two-at-a-time limit (F-0248), then its
    /// WebP variants go first and the original last, so a write cut short leaves nothing that looks
    /// done (F-0033, T-0122); any other file is written as it is.
    /// </summary>
    /// <param name="media">The store.</param>
    /// <param name="name">The file's media name.</param>
    /// <param name="data">Its bytes, already checked.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>How many files it wrote: the original and its variants.</returns>
    public static async Task<int> StoreAsync(IMediaStore media, string name, byte[] data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (!ImageProcessor.IsProcessable(name))
        {
            await media.WriteAsync(name, data, cancellationToken);
            return 1;
        }

        var image = await ProcessAsync(name, data, cancellationToken);
        foreach (var variant in image.Variants)
        {
            await media.WriteAsync(variant.Name, variant.Data, cancellationToken);
        }

        await media.WriteAsync(name, image.Original, cancellationToken);
        return image.Variants.Count + 1;
    }

    /// <summary>
    /// Gets whether an upload must be refused for want of a description: every image needs its alt
    /// text. Each way in asks before it reads the file (T-0205).
    /// </summary>
    /// <param name="fileName">The name it's uploaded with.</param>
    /// <param name="alt">The description given, if any.</param>
    /// <returns>True for an image without one.</returns>
    public static bool NeedsDescription(string fileName, string? alt) =>
        ImageProcessor.IsProcessable(fileName) && string.IsNullOrWhiteSpace(alt);

    /// <summary>
    /// Runs other work on images within the same limit, two at a time across the app, such as
    /// drawing a logo's icons (T-0177).
    /// </summary>
    /// <typeparam name="T">The result.</typeparam>
    /// <param name="work">The work.</param>
    /// <param name="cancellationToken">Stops the wait for a turn.</param>
    /// <returns>The work's result.</returns>
    public static async Task<T> InTurnAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await Processing.WaitAsync(cancellationToken);
        try
        {
            return work();
        }
        finally
        {
            Processing.Release();
        }
    }

    /// <summary>The largest file accepted, in bytes (20 MB).</summary>
    public const long MaxBytes = 20 * 1024 * 1024;

    /// <summary>The longest description (alt text) kept with an image.</summary>
    public const int MaxAltLength = 300;

    /// <summary>The most pixels an image may have (50 megapixels): more is likely a decompression bomb.</summary>
    public const long MaxPixels = 50_000_000;

    /// <summary>Gets the file types accepted, as extensions.</summary>
    public static IReadOnlySet<string> AllowedExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".pdf", ".svg", ".txt", ".md", ".csv", ".zip",

        // Data files (T-0152). Like every file but a raster image, they download. Never scripts or
        // stylesheets: /media is the site's own origin, which the CSP trusts for both.
        ".json", ".yaml", ".yml", ".toml",
    };

    /// <summary>Checks and stores a file.</summary>
    /// <param name="fileName">The name it was uploaded with.</param>
    /// <param name="data">Its bytes.</param>
    /// <param name="cancellationToken">Stops the upload.</param>
    /// <param name="alt">An image's description, kept with it for the next time it's chosen (F-0139).</param>
    /// <param name="replaceDescription">
    /// Whether a description given replaces one already stored; false keeps the stored one, for
    /// authors, whose upload of a shared image shouldn't change what others are offered (T-0122).
    /// </param>
    /// <returns>What happened.</returns>
    public async Task<UploadOutcome> UploadAsync(string fileName, byte[] data, CancellationToken cancellationToken, string? alt = null, bool replaceDescription = true)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(data);
        var extension = System.IO.Path.GetExtension(fileName);
        if (!AllowedExtensions.Contains(extension))
        {
            return new MediaRejected($"{extension} files aren't accepted; allowed: {string.Join(", ", AllowedExtensions.Order(StringComparer.Ordinal))}.");
        }

        if (data.Length == 0 || data.Length > MaxBytes)
        {
            return new MediaRejected($"The file must be between 1 byte and {MaxBytes / (1024 * 1024)} MB.");
        }

        if (Check(extension, data) is { } problem)
        {
            return new MediaRejected(problem);
        }

        var name = $"{Convert.ToHexStringLower(SHA256.HashData(data))[..12]}-{SafeName(fileName)}";
        var isImage = ImageProcessor.IsProcessable(name);
        var description = isImage ? await KeepDescriptionAsync(name, alt, replaceDescription, cancellationToken) : null;
        if (await media.OpenAsync(name, cancellationToken) is { } existing)
        {
            await existing.Content.DisposeAsync();
            return new MediaUploaded(Describe(name, isImage) with { Alt = description });
        }

        await StoreAsync(media, name, data, cancellationToken);
        Interlocked.Increment(ref _changes);
        await reloader.ReloadAfterWriteAsync(content);
        return new MediaUploaded(Describe(name, isImage) with { Alt = description });
    }

    /// <summary>
    /// Keeps an image's description (alt text) in <c>settings/media.json</c>, so the media picker,
    /// the media page and the editor MCP can offer it when the image is chosen again (F-0139).
    /// </summary>
    /// <param name="name">The file's name.</param>
    /// <param name="alt">The description; empty removes it.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>Saved; unchanged (it already said this); unreadable (the stored file doesn't parse: nothing written); or a conflict when someone else changed the file meanwhile, twice.</returns>
    public Task<SettingsSaveResult> SetDescriptionAsync(string name, string? alt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = Tidy(alt);
        return UpdateSettingsAsync(
            (_, descriptions) =>
            {
                if (text is null)
                {
                    return descriptions.Remove(name);
                }

                if (descriptions.TryGetValue(name, out var old) && old == text)
                {
                    return false;
                }

                descriptions[name] = text;
                return true;
            },
            cancellationToken);
    }

    // The description to keep, or the stored one when none is given; a failed write keeps the text
    // for this answer and loses only the memory of it.
    private async Task<string?> KeepDescriptionAsync(string name, string? alt, bool replace, CancellationToken cancellationToken)
    {
        var stored = (await ReadSettingsAsync(cancellationToken)).Descriptions.GetValueOrDefault(name);
        if (Tidy(alt) is { } text && (replace || stored is null))
        {
            await SetDescriptionAsync(name, text, cancellationToken);
            return text;
        }

        return stored;
    }

    private static string? Tidy(string? alt)
    {
        var text = alt?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > MaxAltLength ? text[..MaxAltLength] : text;
    }

    /// <summary>
    /// Deletes a stored file and its generated image variants for good (T-0110). Posts and pages
    /// that still link to it then show a broken link: the caller warns first.
    /// </summary>
    /// <param name="name">The file's name, as listed.</param>
    /// <param name="cancellationToken">Stops the delete.</param>
    /// <returns>How many files went (the original and its variants); 0 when there was none.</returns>
    public async Task<int> DeleteAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        var stem = System.IO.Path.GetFileNameWithoutExtension(name) + "-";
        var variants = (await media.ListAsync(cancellationToken))
            .Where(n => n.StartsWith(stem, StringComparison.Ordinal) && n.EndsWith("w.webp", StringComparison.Ordinal)
                && int.TryParse(n.AsSpan(stem.Length, n.Length - stem.Length - "w.webp".Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _));

        // The original first: once it's gone the file is gone, even if a variant is left over.
        if (!await media.DeleteAsync(name, cancellationToken))
        {
            return 0;
        }

        Interlocked.Increment(ref _changes);

        await SetDescriptionAsync(name, null, cancellationToken);

        var deleted = 1;
        foreach (var variant in variants)
        {
            deleted += await media.DeleteAsync(variant, cancellationToken) ? 1 : 0;
        }

        await reloader.ReloadAfterWriteAsync(content);
        return deleted;
    }

    /// <summary>Lists the stored files, without the generated variants, newest names last.</summary>
    /// <param name="cancellationToken">Stops the listing.</param>
    /// <returns>The files, by name.</returns>
    public async Task<IReadOnlyList<MediaItem>> ListAsync(CancellationToken cancellationToken)
    {
        var names = await media.ListAsync(cancellationToken);
        var (archived, descriptions, _, _) = await ReadSettingsAsync(cancellationToken);
        return [.. names
            .Where(n => !MediaIndex.IsVariant(n))
            .Order(StringComparer.Ordinal)
            .Select(n => Describe(n, ImageProcessor.IsProcessable(n)) with { IsArchived = archived.Contains(n), Alt = descriptions.GetValueOrDefault(n) })];
    }

    /// <summary>
    /// Archives a file or brings it back (T-0111). An archived file is still served, so posts that
    /// link to it keep working, but the media picker no longer offers it. The names are kept in
    /// <c>settings/media.json</c>.
    /// </summary>
    /// <param name="name">The file's name.</param>
    /// <param name="archived">True to archive it, false to bring it back.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>Saved; unchanged (it already was); unreadable (the stored file doesn't parse: nothing written); or a conflict when someone else changed the list meanwhile, twice.</returns>
    public async Task<SettingsSaveResult> SetArchivedAsync(string name, bool archived, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        var saved = await UpdateSettingsAsync((names, _) => archived ? names.Add(name) : names.Remove(name), cancellationToken);
        Interlocked.Increment(ref _changes);
        return saved;
    }

    // Reads settings/media.json, changes it, and writes it back at the version read; once more if
    // someone else wrote it meanwhile. The change says whether it changed anything. A file that
    // doesn't parse isn't empty: writing it back would drop every description and archived name, so
    // nothing is written until someone fixes or restores it (F-0270, as F-0235 for the authors).
    private async Task<SettingsSaveResult> UpdateSettingsAsync(Func<HashSet<string>, Dictionary<string, string>, bool> change, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (archived, descriptions, etag, readable) = await ReadSettingsAsync(cancellationToken);
            if (!readable)
            {
                return SettingsSaveResult.Unreadable;
            }

            if (!change(archived, descriptions))
            {
                return SettingsSaveResult.Unchanged;
            }

            var settings = new MediaSettings(
                [.. archived.Order(StringComparer.Ordinal)],
                descriptions.Count == 0 ? null : new SortedDictionary<string, string>(descriptions, StringComparer.Ordinal));
            var json = System.Text.Json.JsonSerializer.Serialize(settings, MediaJson);
            if (await content.WriteSettingsFileAsync(ContentContainers.MediaSettingsFile, json + "\n", etag, cancellationToken) is not null)
            {
                return SettingsSaveResult.Saved;
            }
        }

        return SettingsSaveResult.Conflict;
    }

    // What settings/media.json holds; unreadable when it's there but doesn't parse, which shows as
    // nothing archived and no descriptions, and stops writes (F-0270).
    private async Task<(HashSet<string> Archived, Dictionary<string, string> Descriptions, string? ETag, bool Readable)> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        if (await content.ReadSettingsFileAsync(ContentContainers.MediaSettingsFile, cancellationToken) is not { } file)
        {
            return ([], new(StringComparer.Ordinal), null, true);
        }

        try
        {
            var settings = System.Text.Json.JsonSerializer.Deserialize<MediaSettings>(file.Text, MediaJson);
            return (
                new HashSet<string>(settings?.Archived?.Where(n => n is not null) ?? [], StringComparer.Ordinal),
                new Dictionary<string, string>(settings?.Descriptions?.Where(d => d.Key is not null && d.Value is not null) ?? [], StringComparer.Ordinal),
                file.ETag,
                true);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
            // Not only JsonException: a shape the parser didn't foresee is just as unreadable (F-0235).
            return ([], new(StringComparer.Ordinal), file.ETag, false);
        }
    }

    /// <summary>Turns an uploaded file's name into a safe media name: lowercase letters, digits, dots, hyphens.</summary>
    /// <param name="fileName">The uploaded name.</param>
    /// <returns>Such as <c>my-photo.jpg</c>.</returns>
    internal static string SafeName(string fileName)
    {
        var extension = System.IO.Path.GetExtension(fileName).ToUpperInvariant() switch
        {
            ".JPEG" => ".jpg",
            var e => e.ToLowerInvariantSafe(),
        };
        var stem = new StringBuilder();
        foreach (var ch in System.IO.Path.GetFileNameWithoutExtension(fileName).Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                stem.Append(char.ToLowerInvariant(ch));
            }
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark
                && stem.Length > 0 && stem[^1] != '-')
            {
                stem.Append('-');
            }
        }

        var safe = stem.ToString().Trim('-');
        if (safe.Length > 60)
        {
            safe = safe[..60].TrimEnd('-');
        }

        // A WebP named like a generated variant (hero-1920w.webp) would be taken for one and left
        // out of Media (F-0247): hero-1920-w.webp.
        if (extension == ".webp" && LooksLikeVariant(safe))
        {
            safe = safe[..^1] + "-w";
        }

        return (safe.Length == 0 ? "file" : safe) + extension;
    }

    // Ends in digits and "w", at the start or after a hyphen, as a variant's stem does (MediaIndex.IsVariant).
    private static bool LooksLikeVariant(string stem)
    {
        if (stem.Length < 2 || stem[^1] != 'w')
        {
            return false;
        }

        var digits = stem.AsSpan(0, stem.Length - 1);
        var start = digits.LastIndexOfAnyExceptInRange('0', '9') + 1;
        return start < digits.Length && (start == 0 || digits[start - 1] == '-');
    }

    // Contents must match the type: an image must decode and not be huge, other types must start
    // the way their format does.
    /// <summary>
    /// Why a file can't be stored, or null when it can: the type must be allowed and match the
    /// contents (images must decode and stay under <see cref="MaxPixels"/>). The backup import
    /// checks files with it too.
    /// </summary>
    /// <param name="fileName">The file's name, for its type.</param>
    /// <param name="data">Its bytes.</param>
    /// <returns>The problem, or null.</returns>
    public static string? Problem(string fileName, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(data);
        var extension = System.IO.Path.GetExtension(fileName);
        if (!AllowedExtensions.Contains(extension))
        {
            return $"{extension} files aren't accepted.";
        }

        return data.Length == 0 || data.Length > MaxBytes ? "The file is empty or larger than 20 MB." : Check(extension, data);
    }

    private static string? Check(string extension, byte[] data)
    {
        switch (extension.ToUpperInvariant())
        {
            case ".JPG" or ".JPEG" or ".PNG" or ".WEBP":
                try
                {
                    if (!ImageProcessor.LoadsAs("x" + extension, data))
                    {
                        return ImageProcessor.IsImage(data)
                            ? $"The file isn't a {extension.TrimStart('.').ToUpperInvariant()} image, as its name says."
                            : "The file isn't a readable image.";
                    }

                    var (width, height) = ImageProcessor.Measure(data);
                    return (long)width * height > MaxPixels ? $"The image is too large ({width} × {height} pixels; at most {MaxPixels / 1_000_000} megapixels)." : null;
                }
                catch (NetVips.VipsException)
                {
                    return "The file isn't a readable image.";
                }

            case ".PDF":
                return Starts(data, "%PDF-"u8) ? null : "The file isn't a PDF.";
            case ".ZIP":
                return Starts(data, "PK\u0003\u0004"u8) ? null : "The file isn't a ZIP archive.";
            case ".SVG":
                return Encoding.UTF8.GetString(data.AsSpan(0, Math.Min(data.Length, 4096))).Contains("<svg", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : "The file isn't an SVG image.";
            default:
                // Text: valid UTF-8 without NUL bytes; JSON and YAML must also parse.
                string text;
                try
                {
                    text = new UTF8Encoding(false, true).GetString(data);
                }
                catch (DecoderFallbackException)
                {
                    return "The file isn't UTF-8 text.";
                }

                return text.Contains('\0', StringComparison.Ordinal) ? "The file isn't plain text."
                    : extension.ToUpperInvariant() switch
                    {
                        ".JSON" => JsonProblem(data),
                        ".YAML" or ".YML" => YamlProblem(text),
                        _ => null,
                    };
        }
    }

    private static string? JsonProblem(byte[] data)
    {
        // A byte order mark, as Notepad and Windows PowerShell 5 write, is no reason to refuse a
        // file (F-0220); the parser takes the bytes after it.
        var json = data.AsMemory();
        if (json.Span.StartsWith(Encoding.UTF8.Preamble))
        {
            json = json[Encoding.UTF8.Preamble.Length..];
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return null;
        }
        catch (System.Text.Json.JsonException e)
        {
            return $"The file isn't valid JSON (line {(e.LineNumber ?? 0) + 1}).";
        }
    }

    private static string? YamlProblem(string text)
    {
        // The parser reads events only: an alias isn't expanded, so a "billion laughs" file costs
        // no more than its length.
        try
        {
            var parser = new YamlDotNet.Core.Parser(new StringReader(text));
            while (parser.MoveNext())
            {
            }

            return null;
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            return $"The file isn't valid YAML (line {e.Start.Line}).";
        }
    }

    private static bool Starts(byte[] data, ReadOnlySpan<byte> signature) => data.AsSpan().StartsWith(signature);

    private MediaItem Describe(string name, bool isImage) =>
        catalog.Current.Media.Find(name) is { } info
            ? new MediaItem(name, isImage, info.Width, info.Height)
            : new MediaItem(name, isImage);
}

/// <summary>String helpers the analyzers accept.</summary>
internal static class MediaNameExtensions
{
    /// <summary>Lower-cases an ASCII extension (CA1308 prefers upper case for comparisons; this is for names).</summary>
    /// <param name="value">The extension.</param>
    /// <returns>It in lower case.</returns>
    public static string ToLowerInvariantSafe(this string value) =>
        string.Create(value.Length, value, (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                span[i] = char.ToLowerInvariant(source[i]);
            }
        });
}

/// <summary><c>settings/media.json</c>: the archived files' names (T-0111) and the images' descriptions (F-0139).</summary>
/// <param name="Archived">The archived files' names.</param>
/// <param name="Descriptions">Each described image's alt text, by name; left out when there are none.</param>
internal sealed record MediaSettings(
    IReadOnlyList<string> Archived,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Descriptions = null);
