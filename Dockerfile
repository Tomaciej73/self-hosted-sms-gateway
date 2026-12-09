# syntax=docker/dockerfile:1
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.405
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16

FROM --platform=$BUILDPLATFORM ${SDK_IMAGE} AS build
ARG TARGETARCH
ARG BUILD_CONFIGURATION=Release
ARG DATA_DIRECTORY=/data
ARG STATE_DIRECTORY=/keys
ARG BACKUP_DIRECTORY=/backups
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY src/SmsGateway.Domain/SmsGateway.Domain.csproj src/SmsGateway.Domain/
COPY src/SmsGateway.Application/SmsGateway.Application.csproj src/SmsGateway.Application/
COPY src/SmsGateway.Infrastructure/SmsGateway.Infrastructure.csproj src/SmsGateway.Infrastructure/
COPY src/SmsGateway.Web/SmsGateway.Web.csproj src/SmsGateway.Web/
RUN dotnet restore src/SmsGateway.Web -a "$TARGETARCH"
COPY src/ src/
RUN dotnet publish src/SmsGateway.Web -c "$BUILD_CONFIGURATION" -a "$TARGETARCH" --no-restore -o /publish
RUN install -d -m 0700 "/volume-layout${DATA_DIRECTORY}" "/volume-layout${STATE_DIRECTORY}" "/volume-layout${BACKUP_DIRECTORY}"

FROM ${RUNTIME_IMAGE}
WORKDIR /app
COPY --from=build /publish/ ./
COPY --from=build --chown=app:app /volume-layout/ /
USER $APP_UID
ENTRYPOINT ["dotnet", "SmsGateway.Web.dll"]
