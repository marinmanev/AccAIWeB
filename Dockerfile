# AccAI Web: docker build -t accai-web .
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Directory.Build.props AccAIWeb.sln ./
COPY src/AccAI.Core/AccAI.Core.csproj src/AccAI.Core/
COPY src/AccAI.Data/AccAI.Data.csproj src/AccAI.Data/
COPY src/AccAI.Data.Postgres/AccAI.Data.Postgres.csproj src/AccAI.Data.Postgres/
COPY src/AccAI.Printing/AccAI.Printing.csproj src/AccAI.Printing/
COPY src/AccAI.Web/AccAI.Web.csproj src/AccAI.Web/
RUN dotnet restore src/AccAI.Web/AccAI.Web.csproj
COPY src/ src/
# The assistant's help about the program is built into AccAI.Data.dll.
COPY docs/assistant-knowledge/ docs/assistant-knowledge/
RUN dotnet publish src/AccAI.Web/AccAI.Web.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
# Cookie keys and NAP's SAF-T schema live outside the image, on volumes.
RUN mkdir -p /data/keys /data/nap /data/regulatory && chown -R app:app /data
USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DataProtection__KeysPath=/data/keys \
    Saft__SchemaFolder=/data/nap \
    Database__Provider=Postgres
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s CMD ["dotnet", "AccAI.Web.dll", "--health-probe"]
ENTRYPOINT ["dotnet", "AccAI.Web.dll"]
