FROM node:22-bookworm-slim AS web
WORKDIR /work/src/Web
COPY src/Web/package*.json ./
RUN npm ci
COPY src/Web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /work
COPY src/Host/Life.csproj src/Host/
RUN dotnet restore src/Host/Life.csproj
COPY src/Host/ src/Host/
COPY src/Mcp/tools.json src/Mcp/raw-tools.json src/Mcp/
COPY --from=web /work/src/Host/wwwroot/ src/Host/wwwroot/
RUN dotnet publish src/Host/Life.csproj -c Release --no-restore -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
LABEL io.lifeline.erasure-format=google-record-v1
LABEL io.lifeline.manual-trip-erasure=v1
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir -p /state/keys && chown -R app:app /state
ENV KEY_DIRECTORY=/state/keys
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet","Life.dll"]
