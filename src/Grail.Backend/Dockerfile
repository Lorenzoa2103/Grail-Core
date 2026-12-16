FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/Grail.Core/Grail.Core.csproj src/Grail.Core/
COPY src/Grail.Backend/Grail.Backend.csproj src/Grail.Backend/
RUN dotnet restore src/Grail.Backend/Grail.Backend.csproj

COPY src/Grail.Core/ src/Grail.Core/
COPY src/Grail.Backend/ src/Grail.Backend/
RUN dotnet publish src/Grail.Backend/Grail.Backend.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
ENV GRAIL_BACKEND_DB_PATH=/tmp/grail-backend.db

COPY --from=build /app/publish .
USER $APP_UID
EXPOSE 8080

ENTRYPOINT ["dotnet", "Grail.Backend.dll"]

