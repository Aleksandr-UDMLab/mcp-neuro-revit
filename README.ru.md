[English](README.md) | **Русский**

![Neuro Revit MCP управляет WPF-окном плагина Revit](docs/assets/neuro-hero.ru.svg)

# Neuro Revit MCP

Neuro Revit MCP соединяет ИИ-ассистентов с Autodesk Revit 2020–2027 в Windows x64. Используйте его для проверки моделей, тестирования WPF-окон плагинов и автоматизации повторяющихся задач.

## Как это работает

Сервер MCP и плагин Revit работают на одном компьютере. Например, попросите ИИ-ассистента найти окно экспорта, ввести имя файла, установить флажок «Объединить в один PDF» и нажать кнопку «Экспорт». [Все 46 инструментов](docs/reference.md) (на английском).

Загружайте неподписанный плагин, только если доверяете пакету. Доверенные клиенты могут выполнять код, получать доступ к модели и изменять её.

## Установка

1. Закройте Revit.
2. Скачайте [ZIP для Windows x64](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip) и [SHA-256](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip.sha256).
3. Распакуйте архив и откройте `Neuro.RevitMcp`.
4. Сначала сохраните резервную копию [настроек клиента](docs/reference.md#installer-behavior) (на английском).
5. Откройте PowerShell в этой папке и запустите установщик для вашего клиента.

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterCursor -LaunchMode Full
   ```

   При необходимости замените `-RegisterCursor` на `-RegisterCodex` или `-RegisterDevin`.

6. Перезапустите клиент и Revit.

## Лицензия

[Apache License 2.0](LICENSE) · [Авторы](NOTICE)
