namespace CovenPad.Core.Validation;

public static class FileNameValidator
{
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars().Union("<>:\"/\\|?*").ToArray();
    private const int MaxLength = 200;

    public static string Normalize(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return "unnamed.bin";
        var name = Path.GetFileName(fileName.Trim().Replace('\\', '/'));
        foreach (var c in InvalidChars) name = name.Replace(c, '_');
        name = name.Replace("..", "_").TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(name)) name = "unnamed.bin";
        if (IsReserved(name)) name = "_" + name;
        if (name.Length > MaxLength)
        {
            var ext = Path.GetExtension(name);
            if (ext.Length > MaxLength - 8) ext = "";
            var cut = MaxLength - ext.Length;
            if (char.IsHighSurrogate(name[cut - 1])) cut--;
            name = name[..cut].TrimEnd(' ', '.') + ext;
            if (IsReserved(name)) name = "_" + name;
        }
        return name;
    }

    private static bool IsReserved(string name)
    {
        var stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "123456789¹²³".Contains(stem[3]));
    }

    public static bool IsValid(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && fileName.Length <= 255 && fileName.IndexOfAny(InvalidChars) < 0 &&
        !fileName.EndsWith('.') && !fileName.EndsWith(' ') && !IsReserved(fileName);
}

public static class TextValidator
{
    public const int MaxMessageChars = 100_000;

    public static (bool Ok, string? Error) Validate(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return (false, "Сообщение пусто");
        if (content.Length > MaxMessageChars) return (false, $"Превышен лимит в {MaxMessageChars} символов");
        return (true, null);
    }
}

public static class TransferValidator
{
    public const long MaxFileSizeBytes = 100L * 1024 * 1024 * 1024; // 100 GB
    public const int MinChunkSize = 64 * 1024;
    public const int MaxChunkSize = 16 * 1024 * 1024;
    public static bool IsSha256(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    public static (bool Ok, string? Error) ValidateNewFile(string? fileName, long sizeBytes, int chunkSize)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return (false, "Не указано имя файла");
        if (sizeBytes < 0) return (false, "Некорректный размер файла");
        if (sizeBytes > MaxFileSizeBytes) return (false, "Файл слишком большой");
        if (chunkSize < MinChunkSize || chunkSize > MaxChunkSize) return (false, "Некорректный размер части файла");
        return (true, null);
    }

    public static int ChunkCount(long sizeBytes, int chunkSize) =>
        sizeBytes == 0 ? 0 : (int)((sizeBytes + chunkSize - 1) / chunkSize);
}

public static class SettingsValidator
{
    public static (bool Ok, string? Error) ValidatePort(int port) =>
        port is >= 1024 and <= 65535 ? (true, null) : (false, "Порт должен быть в диапазоне 1024–65535");
}
