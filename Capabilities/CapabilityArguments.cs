using System.Text.Json;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Strict argument readers shared by all capabilities. Invalid JSON shapes raise
/// <see cref="ArgumentException"/>; capabilities translate that into a structured failure.
/// </summary>
internal static class CapabilityArguments
{
    public static string? GetOptionalString(JsonElement arguments, string property)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => throw new ArgumentException($"Argument '{property}' must be a string.")
        };
    }

    public static string GetRequiredString(JsonElement arguments, string property)
    {
        var value = GetOptionalString(arguments, property);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Argument '{property}' is required and must be a non-empty string.");
        }

        return value.Trim();
    }

    public static bool GetOptionalBool(JsonElement arguments, string property, bool defaultValue)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(property, out var value))
        {
            return defaultValue;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => defaultValue,
            _ => throw new ArgumentException($"Argument '{property}' must be a boolean.")
        };
    }

    public static int? GetOptionalInt(JsonElement arguments, string property)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(property, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        throw new ArgumentException($"Argument '{property}' must be an integer.");
    }

    public static int GetOptionalInt(JsonElement arguments, string property, int defaultValue, int minimum, int maximum)
    {
        var value = GetOptionalInt(arguments, property) ?? defaultValue;
        if (value < minimum || value > maximum)
        {
            throw new ArgumentException($"Argument '{property}' must be between {minimum} and {maximum}.");
        }

        return value;
    }

    public static IReadOnlyList<string> GetOptionalStringList(JsonElement arguments, string property)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(property, out var value))
        {
            return [];
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var single = value.GetString();
            return string.IsNullOrWhiteSpace(single) ? [] : [single];
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var values = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw new ArgumentException($"Argument '{property}' must contain only strings.");
                }

                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    values.Add(text);
                }
            }

            return values;
        }

        throw new ArgumentException($"Argument '{property}' must be a string or an array of strings.");
    }

    public static string GetOptionalEnum(JsonElement arguments, string property, string defaultValue, params string[] allowedValues)
    {
        var value = GetOptionalString(arguments, property);
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        var normalized = value.Trim();
        var match = allowedValues.FirstOrDefault(item => string.Equals(item, normalized, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new ArgumentException($"Argument '{property}' must be one of: {string.Join(", ", allowedValues)}.");
        }

        return match;
    }
}
