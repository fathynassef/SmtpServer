# Builds and runs the WorkerService example: an SMTP server listening on port 9025
# that writes every received message to the console (docker logs).

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source

# Restore first so the package layer is cached until a project file changes.
COPY src/SmtpServer/SmtpServer.csproj src/SmtpServer/
COPY examples/WorkerService/WorkerService.csproj examples/WorkerService/
RUN dotnet restore examples/WorkerService/WorkerService.csproj

COPY LICENSE ./
COPY src/SmtpServer/ src/SmtpServer/
COPY examples/WorkerService/ examples/WorkerService/
RUN dotnet publish examples/WorkerService/WorkerService.csproj \
    --configuration Release \
    --no-restore \
    --output /app \
    -p:GeneratePackageOnBuild=false

FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app
COPY --from=build /app ./

ENV DOTNET_ENVIRONMENT=Production
EXPOSE 9025

# Port 9025 is unprivileged, so the server can run as the image's non-root user.
USER $APP_UID

ENTRYPOINT ["dotnet", "WorkerService.dll"]
