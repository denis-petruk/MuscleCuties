using System.Text.Json;

namespace MuscleCuties.UseCases.Features.Caching;

/// <summary>
/// Compares two screen payloads by their JSON text. Record equality compares lists by reference, so a payload that
/// holds lists would always look changed; comparing the stored form decides "same content" by value. Use it as the
/// <see cref="CachedScreen{T}"/> comparer for every screen whose payload contains a collection.
/// </summary>
public sealed class JsonValueEqualityComparer<T> : IEqualityComparer<T> where T : class
{
    public static readonly JsonValueEqualityComparer<T> Instance = new();

    private JsonValueEqualityComparer()
    {
    }

    public bool Equals(T? x, T? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;
        return string.Equals(Serialize(x), Serialize(y), StringComparison.Ordinal);
    }

    public int GetHashCode(T obj) => StringComparer.Ordinal.GetHashCode(Serialize(obj));

    private static string Serialize(T value) => JsonSerializer.Serialize(value);
}
