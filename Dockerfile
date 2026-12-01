FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER root
RUN apt-get update \
 && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
 && rm -rf /var/lib/apt/lists/*
USER $APP_UID
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY dotnet-tools.json ./
COPY ["WarehousePortfolio/WarehousePortfolio.csproj", "WarehousePortfolio/"]
RUN dotnet restore "WarehousePortfolio/WarehousePortfolio.csproj"
COPY WarehousePortfolio/ WarehousePortfolio/
RUN dotnet tool restore \
 && dotnet ef migrations bundle \
      --project WarehousePortfolio/WarehousePortfolio.csproj \
      --configuration $BUILD_CONFIGURATION \
      --output /app/efbundle \
      --force
WORKDIR /src/WarehousePortfolio
RUN dotnet publish "WarehousePortfolio.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS migrate
USER root
COPY --from=build /app/efbundle /app/efbundle
RUN chmod 755 /app/efbundle && chown "$APP_UID:$APP_UID" /app/efbundle
USER $APP_UID
ENTRYPOINT ["/app/efbundle"]

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "WarehousePortfolio.dll"]
