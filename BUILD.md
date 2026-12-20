EN: # PocketDiag 1.0.0 · source distribution

Use Windows x64, PowerShell 7.3+, the .NET SDK selected by global.json, Visual Studio Build Tools with the x64 C++ toolchain and the Windows SDK. Package restore uses nuget.org unless packages are cached. The English catalog lives in locales/en.json.

Run from the extracted project directory.

    .\scripts\build.ps1
    .\scripts\build-en.ps1

The Russian executable is written to artifacts/usb/PocketDiag.exe. The English executable is written to artifacts-en/build/usb/PocketDiag.exe. Each command runs the synthetic tests and CLI checks. Use a separate output directory for each language. The English build generates an intermediate project in artifacts-en/english-source. Edit the original sources and catalog.

To check the desktop interface in a Windows session, run the following commands separately in fresh PowerShell sessions.

    .\scripts\test-window.ps1 -Exe .\artifacts\usb\PocketDiag.exe
    .\artifacts-en\english-source\scripts\test-window.ps1 -Exe .\artifacts-en\build\usb\PocketDiag.exe

The checks query hardware, sensors and local Windows logs. They do not run real system file verification. See docs/QuickStart-EN.txt and docs/QuickStart-RU.txt for usage. Signed binaries are not included.

RU:

# PocketDiag 1.0.0 · Сборка из исходного кода

Для сборки необходимы Windows x64, PowerShell 7.3 или новее, версия .NET SDK, указанная в `global.json`, а также Visual Studio Build Tools с инструментами компиляции C++ для x64 и Windows SDK.

Восстановление пакетов выполняется через nuget.org, если необходимые пакеты отсутствуют в кэше. Каталог английской локализации находится в `locales/en.json`.

## Сборка

Выполните следующие команды из распакованной папки проекта:

```powershell
.\scripts\build.ps1
.\scripts\build-en.ps1
```

Русская версия программы сохраняется в:

`artifacts/usb/PocketDiag.exe`

Английская версия программы сохраняется в:

`artifacts-en/build/usb/PocketDiag.exe`

Каждая команда запускает синтетические тесты и проверки интерфейса командной строки (CLI).

Для каждого языка используется отдельная папка сборки. При сборке английской версии создаётся промежуточный проект в `artifacts-en/english-source`.

Вносите изменения в оригинальные исходные файлы и каталог локализации.

## Проверка интерфейса

Для проверки оконного интерфейса в среде Windows выполните следующие команды отдельно, в новых сеансах PowerShell:

```powershell
.\scripts\test-window.ps1 -Exe .\artifacts\usb\PocketDiag.exe
```

```powershell
.\artifacts-en\english-source\scripts\test-window.ps1 -Exe .\artifacts-en\build\usb\PocketDiag.exe
```

В ходе проверок запрашиваются сведения об оборудовании, показания датчиков и данные локальных журналов Windows.

Фактическая проверка целостности системных файлов не выполняется.

Инструкции по использованию программы находятся в следующих файлах:

- `docs/QuickStart-EN.txt` — английская версия.
- `docs/QuickStart-RU.txt` — русская версия.

Исполняемые файлы с цифровой подписью не входят в комплект поставки.
