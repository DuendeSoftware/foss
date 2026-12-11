// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;

namespace Duende.IdentityModel.Internal;

internal static class EndpointBaseAddress
{
    private static readonly char[] PathSeparators = ['/', '\\'];
    private static readonly char[] PathTerminators = ['?', '#'];
    private static readonly Regex EncodedSequence = new("%[0-9A-Fa-f]{2}", RegexOptions.CultureInvariant);

    /// <summary>
    /// Checks that <paramref name="endpoint"/> starts with <paramref name="baseAddress"/> and that the match ends
    /// at a path segment boundary, so that a base address of <c>https://host/tenant1</c> does not match
    /// <c>https://host/tenant1-other</c>. A trailing slash on <paramref name="baseAddress"/> is ignored.
    /// </summary>
    public static bool StartsWithBaseAddress(string endpoint, string baseAddress, StringComparison comparison)
    {
        baseAddress = baseAddress.RemoveTrailingSlash();

        return string.Equals(endpoint, baseAddress, comparison) ||
               endpoint.StartsWith(baseAddress + "/", comparison) ||
               endpoint.StartsWith(baseAddress + "?", comparison) ||
               endpoint.StartsWith(baseAddress + "#", comparison);
    }

    /// <summary>
    /// Checks that the path of <paramref name="endpoint"/> is within the path of <paramref name="baseAddress"/>.
    /// When the base address has a path, the endpoint's path, as written, must not contain anything a server could
    /// resolve differently: dot segments, percent-encoded separators, double-encoded characters, or dot segments
    /// with parameters (<c>..;x</c>). Its segments are then compared as they are.
    /// </summary>
    public static bool IsPathWithinBaseAddress(Uri endpoint, Uri baseAddress, StringComparison comparison)
    {
        var baseSegments = GetSegments(baseAddress);
        if (baseSegments is null)
        {
            return false;
        }

        if (baseSegments.Count == 0)
        {
            return true;
        }

        var endpointSegments = GetSegments(endpoint);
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

    // Uses the path as written, because Uri already removes dot segments, which would hide the ones that a server
    // that decodes first would resolve differently.
    private static List<string>? GetSegments(Uri uri)
    {
        var segments = new List<string>();

        foreach (var rawSegment in GetOriginalPath(uri).Split(PathSeparators))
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
        var url = uri.OriginalString;
        var authorityStart = url.IndexOf("://", StringComparison.Ordinal) + 3;
        var pathStart = url.IndexOfAny(['/', '\\', '?', '#'], authorityStart);
        if (pathStart < 0 || url[pathStart] is '?' or '#')
        {
            return string.Empty;
        }

        var pathEnd = url.IndexOfAny(PathTerminators, pathStart);
        return pathEnd < 0 ? url.Substring(pathStart) : url.Substring(pathStart, pathEnd - pathStart);
    }

    private static bool IsAmbiguous(string segment)
    {
        if (segment.IndexOfAny(PathSeparators) >= 0 || EncodedSequence.IsMatch(segment))
        {
            return true;
        }

        var semicolon = segment.IndexOf(';');
        var name = semicolon < 0 ? segment : segment.Substring(0, semicolon);
        return name is "." or "..";
    }
}
