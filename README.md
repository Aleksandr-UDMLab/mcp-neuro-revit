**English** | [Русский](README.ru.md)

![Neuro Revit MCP controlling a Revit add-in’s WPF dialog](docs/assets/neuro-hero.svg)

# Neuro Revit MCP

Neuro Revit MCP connects AI assistants to Autodesk Revit 2020–2027 on Windows x64. Use it to inspect models, test add-in WPF dialogs and automate repetitive tasks.

## How it works

The MCP server and Revit add-in run on the same computer. For example, ask the assistant to find the export dialog, enter a file name, check ‘Combine into one PDF’ and click ‘Export’. [Explore all 46 tools](docs/reference.md).

Load the unsigned add-in only if you trust the package. Trusted clients can run code and change the model.

## Installation

1. Close Revit.
2. Download the [Windows x64 ZIP](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip) and [SHA-256](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip.sha256).
3. Extract the archive and open `Neuro.RevitMcp`.
4. Back up your [client settings](docs/reference.md#installer-behavior).
5. Open PowerShell in that folder and run the installer for your client.

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterCursor -LaunchMode Full
   ```

   Swap `-RegisterCursor` for `-RegisterCodex` or `-RegisterDevin` when needed.

6. Restart the client and Revit.

## License

[Apache License 2.0](LICENSE) · [Credits](NOTICE)
