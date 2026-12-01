# Пересборка с изменённой LibVLCSharp

**Русский** · [English](en/binding-rebuild.md)

TruckRadio позволяет указать совместимую сборку LibVLCSharp через MSBuild-свойство `LibVLCSharpPath`. Путь по умолчанию сохраняет используемую библиотеку 3.10.2. Пользователь может получить её исходники, внести изменения и пересобрать приложение с новым DLL.

## Исходная версия

Проверка выполнена с LibVLCSharp source commit `3082c09ca955131c705fc4767fde03e9c4a14999`, соответствующим метаданным используемого пакета 3.10.2. Уведомления VideoLAN и LGPL из этого исходного архива сохраняются. [Архив исходников](https://codeload.github.com/videolan/libvlcsharp/tar.gz/3082c09ca955131c705fc4767fde03e9c4a14999)

Приложенный `tools/release/binding-rebuild/ModifiedLibVLCSharp.csproj` собирает desktop-вариант исходной библиотеки для .NET 10. Он использует C#-файлы из распакованного `src/LibVLCSharp`, исключая платформенные мобильные реализации. Требуется .NET SDK 10. Сборка других целевых платформ выполняется по исходному проекту VideoLAN.

Укажите путь к распакованному исходнику и отдельную папку результатов.

```powershell
dotnet build tools/release/binding-rebuild/ModifiedLibVLCSharp.csproj -c Release --artifacts-path lab/binding-rebuild/artifacts -p:LibVLCSharpSourcePath=C:/sources/libvlcsharp/src/LibVLCSharp
```

Затем укажите полученный DLL при сборке плеера.

```powershell
dotnet publish src/TruckRadio.Desktop/TruckRadio.Desktop.csproj -c Release -r win-x64 --self-contained true --artifacts-path lab/binding-rebuild/app-artifacts -p:PortableBuild=true -p:RuntimeFrameworkVersion=10.0.15 -p:LibVLCSharpPath=C:/sources/TruckRadio/lab/binding-rebuild/artifacts/bin/ModifiedLibVLCSharp/release/LibVLCSharp.dll -o lab/binding-rebuild/app
```

Для запуска приложение требует данные, PCM-кэш, native-декодер, манифест и модуль телеметрии из полного переносимого комплекта. Общие зависимости и ограничения подготовки чистой рабочей копии приведены в [документации разработчика](development.md).

## Проверка подмены

В проект включён тестовый `ReplacementProbe.cs` под LGPL-2.1-or-later. При заданной переменной `TRUCKRADIO_LGPL_PROBE` он записывает в указанный файл маркер загрузки изменённой библиотеки. Код предназначен для проверки пересборки. В обычном выпуске используется исходная библиотека VideoLAN.

28.11.2026 в рабочем проекте пересобраны LibVLCSharp из указанных исходников и single-file TruckRadio с этой библиотекой. При запуске EXE записан маркер, загрузились 2742 центра и прошла проверка native-декодера без аудиоустройства. Хеш изменённого DLL отличается от хеша поставляемой библиотеки. Это подтверждает проверенный путь пересборки для desktop .NET 10.

Проверка замены binding и комплект соответствующих исходников native VLC имеют отдельные результаты. Расширенный комплект исходных зависимостей native VLC подготовлен по release-рецептам. Полная пересборка VLC из него не выполнялась.
