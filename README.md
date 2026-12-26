# FinanceTools

## Docker

To deploy FinanceTools as a TrueNAS SCALE custom application, use the published image and configure:

- **Image:** `ghcr.io/petercallioni/finance-tools:latest` or a version tag
- **Container port:** `8080`
- **Host port:** Choose the port you want to use to access the application
- **Environment variable:** `ConnectionStrings__DefaultConnection=Data Source=/data/finance-tools.db`
- **Environment variable:** `ASPNETCORE_ENVIRONMENT=Production`
- **Storage mount:** Mount your TrueNAS dataset path to `/data` with read/write access