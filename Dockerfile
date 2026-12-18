# Grail — build riproducibile dell'exe Windows in container Linux (Task 51).
# Uso consigliato: .\scripts\build-exe.ps1  (vedi docs/BUILD_DOCKER.md)
# Manuale:
#   docker build --target export --output type=local,dest=artifacts .
# Risultato: artifacts/Grail.App.exe (single-file, self-contained, win-x64).
# WPF su Linux richiede EnableWindowsTargeting; se la compilazione XAML fallisce
# sul tuo Docker, usa Dockerfile.windows (container Windows, percorso garantito).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    NUGET_XMLDOC_MODE=skip
COPY . .
RUN dotnet publish src/Grail.App/Grail.App.csproj \
      --configuration Release \
      --runtime win-x64 \
      --self-contained true \
      --output /out \
      -p:PublishSingleFile=true \
      -p:IncludeNativeLibrariesForSelfExtract=true \
      -p:IncludeAllContentForSelfExtract=true \
      -p:EnableCompressionInSingleFile=true \
      -p:EnableWindowsTargeting=true \
      -p:DebugType=none \
      -p:DebugSymbols=false

FROM scratch AS export
COPY --from=build /out/ /
