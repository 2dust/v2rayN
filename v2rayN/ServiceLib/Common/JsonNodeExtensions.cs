namespace ServiceLib.Common;

public static class JsonNodeExtensions
{
    /// <summary>
    /// Gets a child node by path without throwing.
    /// Supports both literal key segments (<c>"a", "b"</c>) and a single dot-separated path (<c>"a.b"</c>).
    /// Returns <see langword="null"/> if any segment is missing, null, invalid, or traverses a non-<see cref="JsonObject"/>.
    /// </summary>
    public static JsonNode? GetPath(this JsonNode? node, params ReadOnlySpan<string> keys)
    {
        if (keys.IsEmpty)
        {
            return node;
        }

        if (node is null)
        {
            return null;
        }

        if (!TryValidateSingleDotPath(keys, out var dotPath))
        {
            return null;
        }

        if (dotPath is not null)
        {
            return GetByDotPath(node, dotPath);
        }

        var current = node;
        foreach (var key in keys)
        {
            if (current is not JsonObject obj || string.IsNullOrEmpty(key) || !obj.TryGetPropertyValue(key, out current))
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>
    /// Gets a typed value from a <see cref="JsonValue"/> at the specified path without throwing or implicit conversions.
    /// </summary>
    public static T? GetValueOrDefault<T>(this JsonNode? node, params ReadOnlySpan<string> keys)
    {
        var target = keys.IsEmpty ? node : node.GetPath(keys);
        return target is JsonValue value && value.TryGetValue<T>(out var result)
            ? result
            : default;
    }

    /// <summary>
    /// Gets a string value at the specified path, or <see langword="null"/> if missing or not a string.
    /// </summary>
    public static string? GetString(this JsonNode? node, params ReadOnlySpan<string> keys)
        => node.GetValueOrDefault<string>(keys);

    /// <summary>
    /// Gets a nullable boolean value at the specified path, or <see langword="null"/> if missing or not a boolean.
    /// </summary>
    public static bool? GetBool(this JsonNode? node, params ReadOnlySpan<string> keys)
    {
        var target = keys.IsEmpty ? node : node.GetPath(keys);
        return target is JsonValue value && value.TryGetValue<bool>(out var result)
            ? result
            : null;
    }

    /// <summary>
    /// Gets a nullable 32-bit integer value at the specified path, or <see langword="null"/> if missing or not an integer.
    /// </summary>
    public static int? GetInt(this JsonNode? node, params ReadOnlySpan<string> keys)
    {
        var target = keys.IsEmpty ? node : node.GetPath(keys);
        return target is JsonValue value && value.TryGetValue<int>(out var result)
            ? result
            : null;
    }

    /// <summary>
    /// Gets or creates nested <see cref="JsonObject"/> instances along the specified path.
    /// Supports both literal key segments (<c>"a", "b"</c>) and a single dot-separated path (<c>"a.b"</c>).
    /// If any existing node along the path is not a <see cref="JsonObject"/>, returns <see langword="null"/> without overwriting it.
    /// </summary>
    public static JsonObject? GetOrCreateObject(this JsonNode? node, params ReadOnlySpan<string> keys)
    {
        if (node is not JsonObject root)
        {
            return null;
        }

        if (keys.IsEmpty)
        {
            return root;
        }

        if (!TryValidateSingleDotPath(keys, out var dotPath))
        {
            return null;
        }

        if (dotPath is not null)
        {
            return GetOrCreateByDotPath(root, dotPath);
        }

        var current = root;
        foreach (var key in keys)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            current = GetOrCreateChildObject(current, key);
            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>
    /// Sets a value at the specified path, creating missing intermediate <see cref="JsonObject"/> instances as needed.
    /// Supports both literal key segments (<c>"a", "b"</c>) and a single dot-separated path (<c>"a.b"</c>).
    /// Returns <see langword="false"/> without overwriting if the root or any intermediate node is not a <see cref="JsonObject"/>, or if the path is invalid.
    /// </summary>
    public static bool SetPath(this JsonNode? node, JsonNode? value, params ReadOnlySpan<string> keys)
    {
        if (node is not JsonObject root || keys.IsEmpty)
        {
            return false;
        }

        if (!TryValidateSingleDotPath(keys, out var dotPath))
        {
            return false;
        }

        if (dotPath is not null)
        {
            var lastDot = dotPath.LastIndexOf('.');
            var parentPath = dotPath.AsSpan(0, lastDot);
            var leafKey = dotPath[(lastDot + 1)..];
            var parent = GetOrCreateByDotPath(root, parentPath);
            if (parent is null)
            {
                return false;
            }

            parent[leafKey] = value;
            return true;
        }

        foreach (var key in keys)
        {
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }
        }

        var targetParent = keys.Length == 1 ? root : root.GetOrCreateObject(keys[..^1]);
        if (targetParent is null)
        {
            return false;
        }

        targetParent[keys[^1]] = value;
        return true;
    }

    private static bool TryValidateSingleDotPath(ReadOnlySpan<string> keys, out string? dotPath)
    {
        dotPath = null;
        if (keys.Length != 1)
        {
            return true;
        }

        var single = keys[0];
        if (string.IsNullOrEmpty(single))
        {
            return false;
        }

        if (!single.Contains('.'))
        {
            return true;
        }

        var remaining = single.AsSpan();
        while (true)
        {
            var dotIndex = remaining.IndexOf('.');
            var segment = dotIndex < 0 ? remaining : remaining[..dotIndex];
            if (segment.IsEmpty)
            {
                return false;
            }

            if (dotIndex < 0)
            {
                break;
            }

            remaining = remaining[(dotIndex + 1)..];
        }

        dotPath = single;
        return true;
    }

    private static JsonNode? GetByDotPath(JsonNode node, ReadOnlySpan<char> path)
    {
        var current = node;
        var remaining = path;
        while (true)
        {
            var dotIndex = remaining.IndexOf('.');
            var segment = dotIndex < 0 ? remaining : remaining[..dotIndex];
            if (current is not JsonObject obj || !obj.TryGetPropertyValue(segment.ToString(), out current))
            {
                return null;
            }

            if (dotIndex < 0)
            {
                return current;
            }

            remaining = remaining[(dotIndex + 1)..];
        }
    }

    private static JsonObject? GetOrCreateByDotPath(JsonObject root, ReadOnlySpan<char> path)
    {
        var current = root;
        var remaining = path;
        while (true)
        {
            var dotIndex = remaining.IndexOf('.');
            var segment = dotIndex < 0 ? remaining : remaining[..dotIndex];
            current = GetOrCreateChildObject(current, segment.ToString());
            if (current is null)
            {
                return null;
            }

            if (dotIndex < 0)
            {
                return current;
            }

            remaining = remaining[(dotIndex + 1)..];
        }
    }

    private static JsonObject? GetOrCreateChildObject(JsonObject current, string key)
    {
        if (!current.TryGetPropertyValue(key, out var next) || next is null)
        {
            var created = new JsonObject();
            current[key] = created;
            return created;
        }

        return next as JsonObject;
    }
}
