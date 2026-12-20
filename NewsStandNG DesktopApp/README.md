# NewsStandNG Desktop

The WPF desktop client reads public stories from the NewsStand API (`GET /api/v1/articles`) and reuses the shared article DTOs from `NigerianNewsGrid.Client`.

## Run locally

Start the API (for example with the repository's `run-services.ps1` script), then run this project. The default endpoint is `https://api.newsstand.ng`.

To point the desktop client at a local API instance, set `NEWSSTAND_API_BASE_URL` before launching it. For example:

```powershell
$env:NEWSSTAND_API_BASE_URL = 'http://localhost:56193'
dotnet run --project '.\NewsStandNG DesktopApp\NewsStandNG DesktopApp.csproj'
```

The setting is a base URL only; the client appends `/api/v1/articles`. The desktop client does not need an API key to read public article fields.
