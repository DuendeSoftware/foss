// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;

namespace Duende.IdentityModel.Internal;

internal static class EndpointBaseAddress
{
    private static readonly char[] PathSeparators = ['/', '\\'];
    private static readonly Regex EncodedSequence = new("%[0-9A-Fa-f]{2}", RegexOptions.CultureInvariant);

    /// <summary>
    /// Checks that <paramref name="endpoint"/> starts with <paramref name="baseAddress"/> and that the match ends
    /// at a path segment boundary, so that a base address of <c>https://host/tenant1</c> does not match
    /// <c>https://host/tenant1-other</c>. A trailing slash on <paramref name="baseAddress"/> is ignored.
    /// </summary>
    public static bool StartsWithBaseAddress(string endpoint, string baseAddress, StringComparison comparison)
    {
        baseAddress = baseAddress.RemoveTrailingSlash();

        if (!endpoint.StartsWith(baseAddress, comparison))
        {
            return false;
        }

        if (endpoint.Length == baseAddress.Length)
        {
            return true;
        }

        var next = endpoint[baseAddress.Length];
        return next is '/' or '?' or '#';
    }

    /// <summary>
    /// Checks that the path of <paramref name="endpoint"/> stays within the path of <paramref name="baseAddress"/>
    /// once dot segments are resolved, including dot segments and separators that are percent-encoded.
    /// When the base address has a path, an endpoint with a segment that a server could still resolve to a dot
    /// segment, such as a double-encoded one or one with parameters (<c>..;x</c>), is not within it.
    /// </summary>
    public static bool IsPathWithinBaseAddress(Uri endpoint, Uri baseAddress, StringComparison comparison)
    {
        var baseSegments = GetResolvedSegments(baseAddress);
        if (baseSegments is null)
        {
            return false;
        }

        if (baseSegments.Count == 0)
        {
            return true;
        }

        var endpointSegments = GetResolvedSegments(endpoint);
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

    private static List<string>? GetResolvedSegments(Uri uri)
    {
        // A server may decode percent-encoded characters before it resolves dot segments, so resolve them on
        // the decoded value, and treat encoded slashes and backslashes as separators.
        var pieces = uri.AbsolutePath
            .Split('/')
            .SelectMany(rawSegment => Uri.UnescapeDataString(rawSegment).Split(PathSeparators))
            .ToList();

        var segments = new List<string>();
        var hasEmptySegment = false;

        for (var i = 0; i < pieces.Count; i++)
        {
            var segment = pieces[i];

            if (segment.Length == 0)
            {
                hasEmptySegment |= i != 0;
                continue;
            }

            if (IsAmbiguous(segment))
            {
                return null;
            }

            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                // Servers differ on whether an empty segment counts when they resolve a following "..".
                if (hasEmptySegment)
                {
                    return null;
                }

                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }

                continue;
            }

            segments.Add(segment);
        }

        return segments;
    }

    // A segment that still has a percent-encoded sequence after one decode may be decoded again by a server, and
    // some servers remove parameters after a semicolon before they resolve dot segments.
    private static bool IsAmbiguous(string segment)
    {
        if (EncodedSequence.IsMatch(segment))
        {
            return true;
        }

        var semicolon = segment.IndexOf(';');
        if (semicolon < 0)
        {
            return false;
        }

        var name = segment.Substring(0, semicolon);
        return name is "." or "..";
    }
}
