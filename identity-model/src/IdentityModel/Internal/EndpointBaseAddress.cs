// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.RegularExpressions;

namespace Duende.IdentityModel.Internal;

internal static class EndpointBaseAddress
{
    private static readonly char[] PathSeparators = ['/', '\\'];
    private static readonly char[] PathTerminators = ['?', '#'];
    private static readonly char[] AuthorityTerminators = ['/', '\\', '?', '#'];
    private static readonly Regex EncodedSequence = new("%[0-9A-Fa-f]{2}", RegexOptions.CultureInvariant);

    /// <summary>
    /// Checks that <paramref name="endpoint"/> starts with <paramref name="baseAddress"/> and that the match ends
    /// at a path segment boundary, so that a base address of <c>https://host/tenant1</c> does not match
    /// <c>https://host/tenant1-other</c>. A trailing slash on <paramref name="baseAddress"/> and an explicit
    /// default port on either side are ignored.
    /// </summary>
    public static bool StartsWithBaseAddress(string endpoint, string baseAddress, StringComparison comparison)
    {
        baseAddress = WithoutDefaultPort(baseAddress.RemoveTrailingSlash());
        endpoint = WithoutDefaultPort(endpoint);

        return string.Equals(endpoint, baseAddress, comparison) ||
               endpoint.StartsWith(baseAddress + "/", comparison) ||
               endpoint.StartsWith(baseAddress + "?", comparison) ||
               endpoint.StartsWith(baseAddress + "#", comparison);
    }

    /// <summary>
    /// Checks that the path of <paramref name="endpoint"/> is within the path of <paramref name="baseAddress"/>.
    /// When the base address has a path, the endpoint's path, as written, must not contain dot segments (also
    /// percent-encoded or with parameters, such as <c>..;x</c>), percent-encoded separators, double-encoded
    /// characters or control characters, and its segments must start with the base address's segments.
    /// The base address is the application's own setting, so its path is used as <see cref="Uri"/> resolves it.
    /// </summary>
    public static bool IsPathWithinBaseAddress(Uri endpoint, Uri baseAddress, StringComparison comparison)
    {
        var baseSegments = GetBaseSegments(baseAddress);
        if (baseSegments.Count == 0)
        {
            return true;
        }

        var endpointSegments = GetEndpointSegments(endpoint);
        if (endpointSegments is null || endpointSegments.Count < baseSegments.Count)
        {
            return false;
        }

        for (var i = 0; i < baseSegments.Count; i++)
        {
            if (!string.Equals(baseSegments[i], endpointSegments[i], comparison))
            {
                return false;
            }
        }

        return true;
    }

    private static List<string> GetBaseSegments(Uri baseAddress) =>
        baseAddress.AbsolutePath
            .Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString)
            .ToList();

    // Uses the path as written, because Uri already removes dot segments and trims whitespace, which would hide
    // the ones that a server or a browser resolves differently.
    private static List<string>? GetEndpointSegments(Uri endpoint)
    {
        var path = GetOriginalPath(endpoint);
        if (path.Any(char.IsControl))
        {
            return null;
        }

        var segments = new List<string>();

        foreach (var rawSegment in path.Split(PathSeparators))
        {
            if (rawSegment.Length == 0)
            {
                continue;
            }

            var segment = Uri.UnescapeDataString(rawSegment);
            if (IsAmbiguous(segment))
            {
                return null;
            }

            segments.Add(segment);
        }

        return segments;
    }

    private static string GetOriginalPath(Uri uri)
    {
        // Uri ignores whitespace at the ends of the URL, so only the ends of the whole URL are trimmed.
        var url = uri.OriginalString.Trim();
        var authorityStart = url.IndexOf("://", StringComparison.Ordinal) + 3;
        var pathStart = url.IndexOfAny(AuthorityTerminators, authorityStart);
        if (pathStart < 0 || url[pathStart] is '?' or '#')
        {
            return string.Empty;
        }

        var pathEnd = url.IndexOfAny(PathTerminators, pathStart);
        return pathEnd < 0 ? url.Substring(pathStart) : url.Substring(pathStart, pathEnd - pathStart);
    }

    private static bool IsAmbiguous(string segment)
    {
        if (segment.IndexOfAny(PathSeparators) >= 0 || EncodedSequence.IsMatch(segment) || segment.Any(char.IsControl))
        {
            return true;
        }

        // Some parsers drop whitespace, so ". ." or "..%20" can still become a dot segment.
        var semicolon = segment.IndexOf(';');
        var name = semicolon < 0 ? segment : segment.Substring(0, semicolon);
        name = new string(name.Where(c => !char.IsWhiteSpace(c)).ToArray());
        return name is "." or "..";
    }

    // "https://host:443/x" and "https://host/x" are the same address, so an explicit default port must not end
    // the match.
    private static string WithoutDefaultPort(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsDefaultPort)
        {
            return url;
        }

        var hostStart = url.IndexOf("://", StringComparison.Ordinal) + 3;
        var hostEnd = url.IndexOfAny(AuthorityTerminators, hostStart);
        var authority = hostEnd < 0 ? url.Substring(hostStart) : url.Substring(hostStart, hostEnd - hostStart);
        var colon = authority.LastIndexOf(':');
        if (colon < 0 || colon < authority.LastIndexOf(']'))
        {
            return url;
        }

        var writtenPort = authority.Substring(colon + 1);
        return int.TryParse(writtenPort, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port == uri.Port
            ? url.Remove(hostStart + colon, authority.Length - colon)
            : url;
    }
}
