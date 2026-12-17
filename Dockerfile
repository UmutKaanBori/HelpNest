# HelpNest — çok aşamalı Linux imajı (Prompt 11).
# Model dosyaları imaja gömülmez: /app/model birim olarak bağlanır ve açılışta model/registry.json'daki SHA-256 ile doğrulanır.
# ImageSharp 3.2 Release derlemesinde Six Labors lisans anahtarı ister (lisans kararı mağaza sahibinde): --build-arg SIXLABORS_LICENSE_KEY=...
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG SIXLABORS_LICENSE_KEY=""
WORKDIR /src
COPY NuGet.Config ./
COPY HelpNest/HelpNest.csproj HelpNest/
RUN dotnet restore HelpNest/HelpNest.csproj
COPY HelpNest/ HelpNest/
RUN dotnet publish HelpNest/HelpNest.csproj -c Release -o /out --no-restore -p:SixLaborsLicenseKey="$SIXLABORS_LICENSE_KEY"

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# Uygulama root olmayan kullanıcıyla çalışır; yazılabilir tek yer /data birimi.
RUN groupadd --system helpnest && useradd --system --gid helpnest --home /app helpnest \
    && mkdir -p /data /app/model && chown -R helpnest:helpnest /data
WORKDIR /app
COPY --from=build /out/ HelpNest/
COPY frontend_web/ frontend_web/
COPY model/registry.json model/registry.json
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS="http://+:8080" \
    HELPNEST_DB=/data/helpnest.db \
    MANAV_DB=/data/manav_v2.db \
    HELPNEST_MODELS_DIR=/data/store-models \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
USER helpnest
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s CMD ["dotnet", "HelpNest/HelpNest.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "HelpNest/HelpNest.dll"]