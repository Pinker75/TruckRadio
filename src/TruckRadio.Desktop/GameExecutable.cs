// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using TruckRadio.Application;

namespace TruckRadio.Desktop;

internal static class GameExecutable
{
    internal static Version Validate(string path)
    {
        TelemetryInstaller.PlainPath(path);
        if (!File.Exists(path) || !string.Equals(Path.GetFileName(path), "eurotrucks2.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("В выбранной папке не найден eurotrucks2.exe.");
        try
        {
            using var input = File.OpenRead(path);
            using var reader = new PEReader(input);
            var headers = reader.PEHeaders;
            if (headers.CoffHeader.Machine != Machine.Amd64 || headers.PEHeader?.Magic != PEMagic.PE32Plus ||
                (headers.CoffHeader.Characteristics & Characteristics.ExecutableImage) == 0 ||
                (headers.CoffHeader.Characteristics & Characteristics.Dll) != 0)
                throw new InvalidDataException("Выберите 64-разрядный EXE ETS2 для Windows.");
        }
        catch (BadImageFormatException error)
        {
            throw new InvalidDataException("Файл ETS2 повреждён или имеет неподдерживаемый формат.", error);
        }
        var info = FileVersionInfo.GetVersionInfo(path);
        var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        if (!GameCompatibility.IsCandidate(version))
            throw new InvalidDataException("Требуется ETS2 1.14 или новее в семействе 1.x с телеметрией SCS SDK 1.01.");
        return version;
    }
}
