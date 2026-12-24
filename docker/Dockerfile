# syntax=docker/dockerfile:1
# One build stage for all services, so shared projects are compiled once. Each service is a separate final target.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Project files first: the restore layer is reused until a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/NotificationSystem.Domain/*.csproj src/NotificationSystem.Domain/
COPY src/NotificationSystem.Contracts/*.csproj src/NotificationSystem.Contracts/
COPY src/NotificationSystem.Application/*.csproj src/NotificationSystem.Application/
COPY src/NotificationSystem.Infrastructure/*.csproj src/NotificationSystem.Infrastructure/
COPY src/NotificationSystem.API/*.csproj src/NotificationSystem.API/
COPY src/NotificationSystem.Realtime/*.csproj src/NotificationSystem.Realtime/
COPY src/NotificationSystem.Workers.Outbox/*.csproj src/NotificationSystem.Workers.Outbox/
COPY src/NotificationSystem.Workers.FCM/*.csproj src/NotificationSystem.Workers.FCM/
RUN for project in API Realtime Workers.Outbox Workers.FCM; do dotnet restore "src/NotificationSystem.$project" || exit 1; done

COPY src/ src/
RUN for project in API Realtime Workers.Outbox Workers.FCM; do \
      dotnet publish "src/NotificationSystem.$project" -c Release --no-restore -o "/app/$project" || exit 1; done

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY docker/healthcheck.sh /usr/local/bin/healthcheck
RUN chmod +x /usr/local/bin/healthcheck
HEALTHCHECK --interval=10s --timeout=8s --start-period=30s --retries=6 CMD ["healthcheck"]
USER $APP_UID

FROM runtime AS api
COPY --from=build /app/API .
ENTRYPOINT ["dotnet", "NotificationSystem.API.dll"]

FROM runtime AS realtime
COPY --from=build /app/Realtime .
ENTRYPOINT ["dotnet", "NotificationSystem.Realtime.dll"]

FROM runtime AS outbox-worker
COPY --from=build /app/Workers.Outbox .
ENTRYPOINT ["dotnet", "NotificationSystem.Workers.Outbox.dll"]

FROM runtime AS fcm-worker
COPY --from=build /app/Workers.FCM .
ENTRYPOINT ["dotnet", "NotificationSystem.Workers.FCM.dll"]
