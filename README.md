# CliampMini

Компактный десктопный виджет интернет-радио для Windows в стиле Winamp 2, работающий как графическая оболочка поверх фонового плеера [`cliamp`](https://github.com/bjarneo/cliamp).

![CliampMini Screenshot](img/screenshot.png)

## Зависимости

- **ОС:** Windows 10 / 11 (x64)
- **Среда выполнения:** [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (или выше; не требуется при сборке `self-contained`)
- **Бэкенд:** исполняемый файл `cliamp.exe` (размещается в папке `cliamp/` рядом с `CliampMini.exe`)

## Установка (Portable)

Приложение не требует установки и не вносит изменений в реестр:

1. Скачайте архив из раздела **Releases** и распакуйте его в любую удобную папку.
2. Поместите `cliamp.exe` в подпапку `cliamp/` рядом с `CliampMini.exe` (если он не включён в релиз).
3. Список избранных радиостанций подгружается из `cliamp/config/favorites.toml` (или `radio_favorites.toml`), а темы оформления — из папки `themes/`.
4. Запустите `CliampMini.exe`.

## Сборка из исходников

Для сборки потребуется установленный **.NET 10 SDK** (или новее):

```bash
git clone [https://github.com/](https://github.com/)<username>/CliampMini.git
cd CliampMini
dotnet publish -c Release -r win-x64 --self-contained false
