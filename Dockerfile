FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish FullTimeAPI/FullTimeAPI.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/sdk:9.0
WORKDIR /app
COPY --from=build /app .
RUN pwsh /app/playwright.ps1 install --with-deps chromium
ENV ASPNETCORE_ENVIRONMENT=Development
EXPOSE 8080
CMD ASPNETCORE_URLS=http://0.0.0.0:${PORT:-8080} dotnet FullTimeAPI.dll
