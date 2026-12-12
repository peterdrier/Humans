using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Humans.Web.Hosting;

/// <summary>
/// Wraps the web-root file provider so upload subfolders that must be served through a gated
/// controller (profile pictures: GDPR gate; issue screenshots: reach check; expense attachments:
/// report authorization) are structurally
/// unreachable by <c>UseStaticFiles</c>. The subpath is canonicalized before the check
/// (repeated separators, <c>.</c>/<c>..</c> segments, <c>\</c>), so alternate spellings of a
/// gated path cannot slip past a raw prefix comparison and still resolve to the same file.
/// </summary>
internal sealed class GatedUploadsFileProvider(IFileProvider inner) : IFileProvider
{
    public IFileInfo GetFileInfo(string subpath) =>
        IsGated(subpath) ? new NotFoundFileInfo(subpath) : inner.GetFileInfo(subpath);

    public IDirectoryContents GetDirectoryContents(string subpath) =>
        IsGated(subpath) ? NotFoundDirectoryContents.Singleton : inner.GetDirectoryContents(subpath);

    public IChangeToken Watch(string filter) => inner.Watch(filter);

    internal static bool IsGated(string subpath)
    {
        var path = NormalizePath(subpath);
        return path.StartsWithSegments("/uploads/profile-pictures", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/uploads/issues", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/uploads/expense-attachments", StringComparison.OrdinalIgnoreCase);
    }

    internal static PathString NormalizePath(string subpath)
    {
        var segments = subpath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var normalized = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (string.Equals(segment, ".", StringComparison.Ordinal))
            {
                continue;
            }
            if (string.Equals(segment, "..", StringComparison.Ordinal))
            {
                if (normalized.Count > 0)
                {
                    normalized.RemoveAt(normalized.Count - 1);
                }
                continue;
            }
            normalized.Add(segment);
        }

        return new PathString("/" + string.Join('/', normalized));
    }
}
