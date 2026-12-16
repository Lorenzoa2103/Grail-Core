FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/GeminiForWindows.Core/GeminiForWindows.Core.csproj src/GeminiForWindows.Core/
COPY src/GeminiForWindows.Backend/GeminiForWindows.Backend.csproj src/GeminiForWindows.Backend/
RUN dotnet restore src/GeminiForWindows.Backend/GeminiForWindows.Backend.csproj

COPY src/GeminiForWindows.Core/ src/GeminiForWindows.Core/
COPY src/GeminiForWindows.Backend/ src/GeminiForWindows.Backend/
RUN dotnet publish src/GeminiForWindows.Backend/GeminiForWindows.Backend.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
ENV BACKEND_DB_PATH=/tmp/geminiforwindows-backend.db

COPY --from=build /app/publish .
USER $APP_UID
EXPOSE 8080

ENTRYPOINT ["dotnet", "GeminiForWindows.Backend.dll"]

