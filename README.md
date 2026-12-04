# Stable Diffusion Launcher 1.35

Приложение Windows на C# и WinForms для запуска и настройки AUTOMATIC1111 Stable Diffusion WebUI. `StableDiffusionLauncher.csproj` содержит параметры сборки. Файлы `catalog.tsv`, `launcher.ico` и `app.manifest` используются при сборке.

Готовый ZIP для Windows доступен на странице [последнего релиза](https://github.com/MuradBagandov/stable-diffusion-launcher/releases/latest).

## Сборка на Windows

1. Установите .NET 8 SDK или откройте проект в Visual Studio 2022 с компонентом «Разработка классических приложений .NET». [Скачать .NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
2. Откройте терминал в папке с `StableDiffusionLauncher.csproj` и выполните команду. Если на компьютере есть .NET Framework 4.8 Developer Pack, сборка использует установленные сборки ссылок. В ином случае SDK скачает их из NuGet. [Скачать .NET Framework 4.8 Developer Pack](https://dotnet.microsoft.com/download/dotnet-framework/net48)

   ```powershell
   dotnet build -c Release
   ```

3. Запустите `bin\Release\net48\StableDiffusionLauncher.exe`. Для запуска нужен .NET Framework 4.8 или 4.8.1. Во вкладке «Параметры» укажите папку вашей установки WebUI с файлом `webui-user.bat`.
