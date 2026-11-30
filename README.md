# Document Management REST API

## 1. Project Overview

This project is a RESTful Document Management API built with ASP.NET Core. It supports uploading documents, listing and retrieving document metadata, downloading document content, and deleting documents.

## 2. Features

- Upload supported documents using `multipart/form-data`.
- Store document metadata in PostgreSQL.
- Store document content in the local filesystem.
- List and retrieve document metadata without returning storage paths.
- Download and delete documents through a controller-based REST API.
- Explore endpoints through Swagger UI in the Development environment.

## 3. Technology Stack

Versions below are read from the project files. The project targets `net10.0`.

| Component | Package or version |
|---|---|
| .NET SDK available in the development environment | 10.0.402 |
| Entity Framework Core | `Microsoft.EntityFrameworkCore` 10.0.15 |
| EF Core design tools | `Microsoft.EntityFrameworkCore.Design` 10.0.15 |
| PostgreSQL EF Core provider | `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 |
| OpenAPI model | `Microsoft.OpenApi` 2.13.1 |
| Swagger generation and UI | `Swashbuckle.AspNetCore` 10.1.0 |
| EF Core in-memory test provider | `Microsoft.EntityFrameworkCore.InMemory` 10.0.15 |
| ASP.NET Core test host | `Microsoft.AspNetCore.Mvc.Testing` 10.0.13 |
| Test SDK | `Microsoft.NET.Test.Sdk` 17.14.1 |
| xUnit | `xunit` 2.9.3; runner 3.1.4 |
| Coverage collector | `coverlet.collector` 6.0.4 |

PostgreSQL itself is not pinned to a version in this repository. The installed EF Core CLI reports version 10.0.15; use an EF CLI version matching the EF Core packages.

## 4. Prerequisites

- .NET 10 SDK.
- A PostgreSQL server and a database user with permission to create and update the application database.
- EF Core command-line tools (`dotnet-ef`) compatible with EF Core 10.0.15.
- Visual Studio or Visual Studio Code with C# support, or another .NET-capable editor.

Install or update the EF Core CLI if needed:

```sh
dotnet tool install --global dotnet-ef --version 10.0.15
```

If it is already installed, use `dotnet tool update --global dotnet-ef --version 10.0.15`.

## 5. Project Structure

```text
DocumentManagement.slnx
├── DocumentManagement.Api
│   ├── Contracts/       # Safe API response contracts
│   ├── Controllers/     # HTTP endpoints
│   ├── Data/            # EF Core DbContext
│   ├── Migrations/      # InitialCreate migration and model snapshot
│   ├── Models/          # Document entity
│   ├── Services/        # Document coordination and local file storage
│   ├── appsettings.json
│   └── Program.cs
└── DocumentManagement.Tests
    ├── DocumentsControllerTests.cs
    ├── DocumentServiceTests.cs
    └── FileStorageServiceTests.cs
```

## 6. Configuration

The API reads its PostgreSQL connection string from `ConnectionStrings:DefaultConnection` and its local storage directory from `FileStorage:StoragePath` in `DocumentManagement.Api/appsettings.json`.

The checked-in configuration contains a placeholder connection string:

```text
Host=localhost;Port=5432;Database=DocumentManagementDb;Username=postgres;Password=YOUR_PASSWORD
```

Set a valid local connection string through an environment variable or another local secret mechanism. Do not commit real credentials. For example, in PowerShell:

```powershell
$env:ConnectionStrings__DefaultConnection = "Host=localhost;Port=5432;Database=DocumentManagementDb;Username=postgres;Password=YOUR_PASSWORD"
```

Or in Bash:

```sh
export ConnectionStrings__DefaultConnection='Host=localhost;Port=5432;Database=DocumentManagementDb;Username=postgres;Password=YOUR_PASSWORD'
```

Replace the placeholder locally; do not put a real password in this README or a committed configuration file.

## 7. Database Setup

1. Start PostgreSQL.
2. Connect to the PostgreSQL server using an administrative account and create the database:

   ```sql
   CREATE DATABASE DocumentManagementDb;
   ```

3. Configure `ConnectionStrings:DefaultConnection` as described above.
4. From the solution root, apply the existing EF Core migration:

   ```sh
   dotnet ef database update --project DocumentManagement.Api/DocumentManagement.Api.csproj --startup-project DocumentManagement.Api/DocumentManagement.Api.csproj
   ```

The migration creates the `Documents` table. A successful `dotnet ef database update` confirms that the configured connection can be opened and the migration applied. The PostgreSQL connection was successfully verified in the development environment. The InitialCreate migration was applied successfully, and the Documents and __EFMigrationsHistory tables were confirmed in the database.
The checked-in connection string uses a placeholder password. The actual development credentials are stored locally using .NET User Secrets and are not committed to the repository.

## 8. File Storage Configuration

The default setting is:

```json
"FileStorage": {
  "StoragePath": "Storage/Documents"
}
```

Relative paths are resolved from the API's content root, which is the `DocumentManagement.Api` directory when run as this project. The storage directory is created when a file is stored. The service rejects a storage path inside the web root (`wwwroot`).

Each physical file is named with a generated GUID and a validated extension. The original filename is metadata only; it is not used as a physical path. File bytes live on disk while metadata lives in PostgreSQL, keeping document contents out of database rows and allowing metadata queries to avoid loading file contents.

## 9. Running the Application

Run the commands from the solution root:

```sh
dotnet restore DocumentManagement.slnx
dotnet ef database update --project DocumentManagement.Api/DocumentManagement.Api.csproj --startup-project DocumentManagement.Api/DocumentManagement.Api.csproj
dotnet run --project DocumentManagement.Api/DocumentManagement.Api.csproj --launch-profile http
```

The `http` launch profile uses Development and listens at `http://localhost:5158`. Open Swagger UI at [http://localhost:5158/swagger](http://localhost:5158/swagger). The `https` launch profile uses `https://localhost:7286` and also configures `http://localhost:5158`.

## 10. Running Automated Tests

Run the full suite from the solution root:

```sh
dotnet test DocumentManagement.slnx
```

The tests cover file storage, document service behavior, upload validation and cleanup, controller responses, routes, Swagger definitions, and protection against exposing storage details. Document service tests use EF Core InMemory and fakes; controller tests use a test server and a fake document service. These are not PostgreSQL integration tests.

If package restore is unavailable but dependencies have already been restored locally, run:

```sh
dotnet test DocumentManagement.slnx --no-restore
```

In the current environment, fresh NuGet access has failed with a TLS authentication error. The no-restore test run has passed with the local package assets.

## 11. API Endpoints

| Method and route | Request | Success response | Important errors |
|---|---|---|---|
| `POST /api/documents` | `multipart/form-data` with a file in the `file` field | `201 Created`, metadata body, and a Location header | `400` missing, empty, unsupported, or mismatched file; `413` file too large; `415` unsupported request media type |
| `GET /api/documents` | None | `200 OK`, metadata array | `500` unexpected server error |
| `GET /api/documents/{id}` | GUID route parameter | `200 OK`, document metadata | `404` document not found; `500` unexpected server error |
| `GET /api/documents/{id}/download` | GUID route parameter | `200 OK`, file content with stored content type and sanitized original filename | `404` document or physical file not found; `500` unexpected server error |
| `DELETE /api/documents/{id}` | GUID route parameter | `204 No Content` | `404` document not found; `500` unexpected server error |

Metadata responses include the document ID, sanitized original filename, content type, file size, and upload time. They do not include the stored filename or physical storage path.

## 12. Upload Validation and File Restrictions

- Maximum file size: **10 MiB (10 × 1,024 × 1,024 bytes)**.
- Empty or missing files are rejected.
- Accepted extensions and declared content types must match:
  - `.pdf` — `application/pdf`
  - `.docx` — `application/vnd.openxmlformats-officedocument.wordprocessingml.document`
  - `.xlsx` — `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`
  - `.png` — `image/png`
  - `.jpg` and `.jpeg` — `image/jpeg`
- The size limit is enforced while streaming, including for non-seekable streams.
- Extension and declared content-type checks do not inspect file signatures. The API does not scan for malware and does not guarantee uploaded content is safe.

## 13. Architecture and Design Decisions

- **Controllers** translate HTTP requests and responses and map known service outcomes to status codes.
- **Services** validate uploads and coordinate metadata persistence with physical file storage.
- **Models** define the `Document` database entity.
- **Data** contains `ApplicationDbContext`, which maps the entity to PostgreSQL through EF Core.
- **Migrations** describe database schema changes.
- **Contracts** define metadata responses that omit internal storage names and paths.
- **File storage** writes file streams to a configurable local directory using generated filenames.

Keeping file bytes on disk and metadata in PostgreSQL avoids storing large file contents in database rows. These two systems do not share an atomic transaction, so partial failures are logged and handled with best-effort cleanup rather than being presented as fully transactional.

## 14. Error Handling

Known request errors use Problem Details responses: invalid uploads return `400`, oversized uploads return `413`, and missing documents or physical files return `404`. Unexpected exceptions are handled by the generic exception handler and return `500` without exposing stack traces, database details, or physical paths.

If metadata saving fails after a file is written, the service attempts to remove the file. Cleanup failure is logged; an orphaned file can remain. During deletion, a physical file is removed before its metadata row. If the database save then fails, the row can remain while its file is gone; this partial failure is logged. A missing physical file during deletion is logged while its metadata is removed.

## 15. Known Limitations

- Service tests use EF Core InMemory and controller tests use a fake service, so they do not validate PostgreSQL behavior.
- NuGet restore and vulnerability scans may be blocked in the current environment by TLS authentication failures to nuget.org. Do not treat a failed scan as a clean scan. If packages are already restored locally, the test suite can run with `--no-restore`.
- Local filesystem storage is intended for this assessment. It does not provide distributed storage, malware scanning, file signature inspection, or atomic coordination with PostgreSQL.
- Database and filesystem operations are not atomic; partial failure scenarios are described above.

## 16. AI Tools and Assistance Disclosure

ChatGPT and OpenAI Codex were used as development assistance tools for debugging, code review, and test development. The developer reviewed the generated code, made implementation decisions, and verified the application through builds, automated tests, and manual API testing.

Areas requiring further improvement include automated PostgreSQL integration testing and file signature validation.
## GitHub Repository

The project is maintained in a public GitHub repository:

https://github.com/PaulSeletaria/DocumentManagement_Seletaria_Paul

The repository includes the source code, automated tests, README, LICENSE, and .gitignore. The main branch has been committed and pushed successfully.

The .gitignore excludes IDE settings, build outputs, test results, local document storage, user-specific project files, and environment files. Actual database credentials are stored locally using .NET User Secrets and are not committed.
