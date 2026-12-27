// Finds, downloads and checks new versions. A release on GitHub has the tag v<version> and carries the portable zip
// and its .sha256 file, both made by tools\make-portable.ps1. The request says nothing about the user, and downloads
// come over HTTPS from GitHub's own hosts only. Nothing is used unless its checksum and the version in it are right.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// Why an update cannot be installed, for the user.
class UpdateException : Exception
{
    internal UpdateException(string message, Exception inner = null) : base(message, inner) { }
}

static class AppVersions
{
    // "v2.1", "2.1" or "2.1.3", with missing parts as 0. Null for anything else.
    internal static Version Parse(string text)
    {
        Match m = Regex.Match((text ?? "").Trim(), @"^[vV]?([0-9]{1,5}(?:\.[0-9]{1,5}){0,3})$");
        if (!m.Success) return null;
        string number = m.Groups[1].Value;
        return Normalize(Version.Parse(number.Contains(".") ? number : number + ".0"));
    }

    internal static Version Normalize(Version v)
    {
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    // Major.minor, and the other parts only if they are not 0.
    internal static string Display(Version version)
    {
        Version v = Normalize(version);
        return v.ToString(v.Revision > 0 ? 4 : v.Build > 0 ? 3 : 2);
    }
}

class Release
{
    internal Version Version;
    internal string Page, Digest = "";
    internal Uri Package, Checksum; // Null if the release does not have them
    internal long Size;

    internal string DisplayVersion { get { return AppVersions.Display(Version); } }

    internal static string PackageName(Version version)
    {
        return "CopyPasteFile-" + AppVersions.Display(version) + "-win-portable.zip";
    }

    // Reads GitHub's answer. Null for a draft, a prerelease or a tag that is not a version.
    internal static Release Parse(string json)
    {
        Dictionary<string, object> root;
        try
        {
            root = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }.DeserializeObject(json) as Dictionary<string, object>;
        }
        catch (Exception e)
        {
            if (!(e is ArgumentException || e is InvalidOperationException)) throw;
            throw new UpdateException("GitHub's answer can't be read.", e);
        }
        if (root == null) throw new UpdateException("GitHub's answer can't be read.");
        Version version = AppVersions.Parse(Text(root, "tag_name"));
        Uri page;
        if (Flag(root, "draft") || Flag(root, "prerelease") || version == null
            || !Uri.TryCreate(Text(root, "html_url"), UriKind.Absolute, out page) || !ReleaseSource.IsAllowed(page))
        {
            return null;
        }
        var release = new Release { Version = version, Page = page.AbsoluteUri };
        object list;
        string name = PackageName(version);
        root.TryGetValue("assets", out list);
        foreach (Dictionary<string, object> asset in (list as object[] ?? new object[0]).OfType<Dictionary<string, object>>())
        {
            Uri url;
            if (!Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out url)) continue;
            if (Text(asset, "name").Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                object size;
                release.Package = url;
                release.Digest = Text(asset, "digest");
                release.Size = asset.TryGetValue("size", out size) && (size is int || size is long) ? Convert.ToInt64(size) : 0;
            }
            else if (Text(asset, "name").Equals(name + ".sha256", StringComparison.OrdinalIgnoreCase))
            {
                release.Checksum = url;
            }
        }
        return release;
    }

    static string Text(Dictionary<string, object> values, string name)
    {
        object value;
        return values.TryGetValue(name, out value) ? value as string ?? "" : "";
    }

    static bool Flag(Dictionary<string, object> values, string name)
    {
        object value;
        return values.TryGetValue(name, out value) && value is bool && (bool)value;
    }
}

// The answer to one request
class Reply : IDisposable
{
    internal int Status;
    internal string Location;
    internal Stream Body = Stream.Null;

    public void Dispose()
    {
        Body.Dispose();
    }
}

class ReleaseSource
{
    internal const long MaxPackage = 50L * 1024 * 1024;
    const int MaxText = 2 * 1024 * 1024, MaxRedirects = 5;

    internal static bool IsAllowed(Uri url)
    {
        return url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && url.UserInfo == ""
            && new[] { "github.com", "api.github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" }
                .Contains(url.DnsSafeHost.ToLowerInvariant());
    }

    // The tests replace it.
    protected virtual Reply Get(Uri url)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.AllowAutoRedirect = false; // See Open
        request.UserAgent = "CopyPasteFile-Updater";
        request.Timeout = 30000;
        request.ReadWriteTimeout = 60000;
        if (url.Host == "api.github.com") request.Accept = "application/vnd.github+json";
        HttpWebResponse response;
        try
        {
            response = (HttpWebResponse)request.GetResponse();
        }
        catch (WebException e)
        {
            response = e.Response as HttpWebResponse;
            if (response == null) throw new UpdateException("GitHub can't be reached. Check your connection, or try again later.", e);
        }
        return new Reply { Status = (int)response.StatusCode, Location = response.Headers["Location"], Body = response.GetResponseStream() };
    }

    // Follows redirects itself, so that they cannot lead anywhere else.
    Reply Open(Uri url)
    {
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowed(url)) throw new UpdateException("Downloads come only from GitHub, but this one points to " + url.Host + ".");
            Reply reply = Get(url);
            if (reply.Status == 200) return reply;
            reply.Dispose();
            if (reply.Status < 301 || reply.Status > 308 || reply.Status == 304)
            {
                throw new UpdateException(reply.Status == 404 ? "GitHub has no such file." : "GitHub answered with error " + reply.Status + ". Try again later.");
            }
            if (!Uri.TryCreate(url, reply.Location ?? "", out url)) throw new UpdateException("GitHub answered with an unusable redirect.");
        }
        throw new UpdateException("The download was redirected too often.");
    }

    // Null if there is no release yet.
    internal Release Latest()
    {
        var address = new Uri(Program.Repository.Replace("https://github.com/", "https://api.github.com/repos/") + "/releases/latest");
        using (Reply reply = Get(address))
        {
            if (reply.Status == 404) return null;
            if (reply.Status != 200) throw new UpdateException("GitHub answered with error " + reply.Status + ". Try again later.");
            return Release.Parse(ReadText(reply.Body));
        }
    }

    // Returns the folder with the checked files of the new version.
    internal string Prepare(Release release, string dataFolder)
    {
        if (release.Package == null || release.Checksum == null)
        {
            throw new UpdateException("This release has no package with a checksum.");
        }
        if (release.Size > MaxPackage) throw new UpdateException("The package is too large.");
        string expected;
        using (Reply reply = Open(release.Checksum))
        {
            expected = ReadHash(ReadText(reply.Body));
        }
        if (expected == null) throw new UpdateException("The checksum of this release can't be read.");
        if (release.Digest.StartsWith("sha256:") && ReadHash(release.Digest.Substring(7)) != expected)
        {
            throw new UpdateException("The checksum file doesn't match GitHub's checksum of the package.");
        }

        string updates = Path.Combine(dataFolder, AppFiles.UpdatesFolder);
        Directory.CreateDirectory(updates);
        string zip = Path.Combine(updates, Release.PackageName(release.Version));
        try
        {
            if (Download(release.Package, zip) != expected) throw new UpdateException("The downloaded package doesn't match its checksum.");
            string folder = Path.Combine(updates, "CopyPasteFile-" + release.DisplayVersion);
            Unpack(zip, folder);
            CheckProgram(Path.Combine(folder, AppFiles.Exe), release.Version);
            return folder;
        }
        catch
        {
            UpdateSwap.CleanUpDownloads(dataFolder);
            throw;
        }
    }

    static string ReadText(Stream stream)
    {
        using (var text = new MemoryStream())
        {
            Copy(stream, MaxText, text.Write);
            return Encoding.UTF8.GetString(text.ToArray());
        }
    }

    static void Copy(Stream source, long limit, Action<byte[], int, int> write)
    {
        var buffer = new byte[81920];
        long total = 0;
        int count;
        while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += count;
            if (total > limit) throw new UpdateException("The download is too large.");
            write(buffer, 0, count);
        }
    }

    // The first word, as sha256sum writes it before the file name. Null if it is not a hash.
    internal static string ReadHash(string text)
    {
        Match m = Regex.Match(text, @"^\uFEFF?\s*([0-9a-fA-F]{64})(?:\s|$)");
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    string Download(Uri url, string file)
    {
        using (Reply reply = Open(url))
        using (SHA256 hash = SHA256.Create())
        {
            using (var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Copy(reply.Body, MaxPackage, delegate(byte[] data, int offset, int count)
                {
                    hash.TransformBlock(data, offset, count, null, 0);
                    target.Write(data, offset, count);
                });
            }
            hash.TransformFinalBlock(new byte[0], 0, 0);
            return BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
        }
    }

    // Only the files a package has, by their names, so that nothing can be written anywhere else.
    internal static void Unpack(string zip, string folder)
    {
        Directory.CreateDirectory(folder);
        try
        {
            using (ZipArchive archive = ZipFile.OpenRead(zip))
            {
                foreach (string name in AppFiles.Package)
                {
                    List<ZipArchiveEntry> entries = archive.Entries.Where(delegate(ZipArchiveEntry e) { return e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase); }).ToList();
                    if (entries.Count != 1) throw new UpdateException("The package is not complete.");
                    using (Stream source = entries[0].Open())
                    using (var target = new FileStream(Path.Combine(folder, name), FileMode.Create, FileAccess.Write))
                    {
                        Copy(source, MaxPackage, target.Write);
                    }
                }
            }
        }
        catch (InvalidDataException e)
        {
            throw new UpdateException("The package is damaged.", e);
        }
    }

    internal static void CheckProgram(string exe, Version version)
    {
        FileVersionInfo info = FileVersionInfo.GetVersionInfo(exe);
        var found = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        if (info.ProductName != Program.Name || found != AppVersions.Normalize(version))
        {
            throw new UpdateException("The package doesn't contain CopyPasteFile " + AppVersions.Display(version) + ".");
        }
    }
}
