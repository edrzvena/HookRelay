# One Dockerfile, five images. Build one with: docker build --target <web|worker|fakeshop|simulator|migrate> .
# Every base image is pinned to an exact patch and written literally in its FROM line so Dependabot can bump it.
# The SDK image bundles runtime 10.0.15, the same patch as every runtime image below.
#
# Images that talk to SQL Server (web, worker, migrate) use the "-extra" chiseled variant, which adds ICU + tzdata:
# Microsoft.Data.SqlClient refuses to run in globalization-invariant mode ("Globalization Invariant Mode is not
# supported"). FakeShop and Simulator never touch SQL and use the smaller plain chiseled images.

# ---------- build: restore once, publish every app ----------
# Runs on the build machine's architecture and cross-publishes for TARGETARCH (fast on Apple Silicon and CI).
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
ARG TARGETARCH
WORKDIR /src

# Project files first, so the restore layer is cached until a dependency changes.
COPY global.json nuget.config dotnet-tools.json Directory.Build.props Directory.Packages.props ./
COPY src/HookRelay.Core/HookRelay.Core.csproj                     src/HookRelay.Core/
COPY src/HookRelay.Infrastructure/HookRelay.Infrastructure.csproj src/HookRelay.Infrastructure/
COPY src/HookRelay.Web/HookRelay.Web.csproj                       src/HookRelay.Web/
COPY src/HookRelay.Worker/HookRelay.Worker.csproj                 src/HookRelay.Worker/
COPY tools/HookRelay.FakeShop/HookRelay.FakeShop.csproj           tools/HookRelay.FakeShop/
COPY tools/HookRelay.Simulator/HookRelay.Simulator.csproj         tools/HookRelay.Simulator/

RUN dotnet tool restore \
 && for p in src/HookRelay.Web src/HookRelay.Worker tools/HookRelay.FakeShop tools/HookRelay.Simulator; do \
      dotnet restore "$p" -a "$TARGETARCH" || exit 1; \
    done

COPY src/ src/
COPY tools/ tools/

RUN dotnet publish src/HookRelay.Web           -c Release -a "$TARGETARCH" --no-restore -o /out/web \
 && dotnet publish src/HookRelay.Worker        -c Release -a "$TARGETARCH" --no-restore -o /out/worker \
 && dotnet publish tools/HookRelay.FakeShop    -c Release -a "$TARGETARCH" --no-restore -o /out/fakeshop \
 && dotnet publish tools/HookRelay.Simulator   -c Release -a "$TARGETARCH" --no-restore -o /out/simulator

# EF Core migrations bundle: one self-contained executable that applies pending migrations.
RUN case "$TARGETARCH" in amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; *) echo "unsupported arch $TARGETARCH"; exit 1 ;; esac \
 && dotnet ef migrations bundle \
      --project src/HookRelay.Infrastructure --startup-project src/HookRelay.Web \
      --self-contained -r "$rid" --configuration Release -o /out/migrate/efbundle

# ---------- runtime images: chiseled (no shell, no package manager), non-root, port 8080 ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble-chiseled-extra AS web
WORKDIR /app
COPY --from=build /out/web .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "HookRelay.Web.dll"]

# Worker needs the ASP.NET Core shared framework too: Hangfire.AspNetCore (via Infrastructure) references it.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble-chiseled-extra AS worker
WORKDIR /app
COPY --from=build /out/worker .
USER $APP_UID
ENTRYPOINT ["dotnet", "HookRelay.Worker.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble-chiseled AS fakeshop
WORKDIR /app
COPY --from=build /out/fakeshop .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "HookRelay.FakeShop.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0.15-noble-chiseled AS simulator
WORKDIR /app
COPY --from=build /out/simulator .
USER $APP_UID
ENTRYPOINT ["dotnet", "HookRelay.Simulator.dll"]

# Takes the connection string as an argument: docker run hookrelay-migrate --connection "<conn>"
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0.15-noble-chiseled-extra AS migrate
WORKDIR /app
COPY --from=build /out/migrate/efbundle .
USER $APP_UID
ENTRYPOINT ["./efbundle"]
