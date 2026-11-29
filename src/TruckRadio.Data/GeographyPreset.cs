using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TruckRadio.Data;

/// <summary>Approved runtime selection; never modifies the frozen catalogue or certifies its coordinates.</summary>
public sealed record GeographyPreset(string ProfileId, IReadOnlyList<string> ArrayIds)
{
    public const string Id = "ets2-quper-expanded-v1";
    public const string DisplayName = "Расширенная радиогеография Quper · приблизительно";
    public const string RelativePath = "data/geography/ets2-quper-expanded-v1.json";
    private const string Snapshot = "71f3e7ffae737729dde78be5e8b6dac88643b29d3da1a006a2724764d09ed7cd";
    // SHA-256 of the approved ordered IDs joined with LF, without a trailing LF.
    private const string SelectionHash = "188b3c6d742fa68792a84aad7284d070ef41e80f5ab2ecd7a724eb69324aecbc";

    public static GeographyPreset Load(string path, CatalogPackage package)
    {
        try {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length is < 1 or > 32768) throw new InvalidDataException();
            var bytes = new byte[(int)input.Length]; input.ReadExactly(bytes);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            var value = document.RootElement;
            JsonContract.UniqueProperties(value);
            JsonContract.Require(value.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
                .SetEquals(["schemaVersion", "id", "snapshot", "profileId", "arrayIds"]));
            JsonContract.Require(value.GetProperty("schemaVersion").GetInt32() == 1 &&
                value.GetProperty("id").GetString() == Id && package.Snapshot == Snapshot &&
                value.GetProperty("snapshot").GetString() == Snapshot &&
                value.GetProperty("profileId").GetString() == "ets2:profile:quper-260");
            var arrays = value.GetProperty("arrayIds").EnumerateArray().Select(a => a.GetString()!).ToArray();
            var known = package.Arrays.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
            JsonContract.Require(arrays.Length == 53 && arrays.Distinct(StringComparer.Ordinal).Count() == arrays.Length &&
                arrays.All(a => a is not null && known.Contains(a)));
            JsonContract.Require(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", arrays)))) == SelectionHash);
            return new("ets2:profile:quper-260", Array.AsReadOnly(arrays));
        } catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException) {
            throw new InvalidDataException("Профиль радиогеографии отсутствует, повреждён или несовместим. Auto недоступен. Восстановите профиль и перезапустите пилот либо примените диагностический список массивов.");
        }
    }
}
