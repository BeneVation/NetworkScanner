# Build from the repository root: docker build -f deploy/Dockerfile -t networkscanner-agent .
# Needs Linux and "--network host". Docker Desktop containers do not see the local network.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /source
COPY Directory.Build.props Directory.Packages.props ./
COPY data data
COPY src src
RUN dotnet publish src/NetworkScanner.Agent -c Release -a $TARGETARCH --self-contained false -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
VOLUME /data
ENTRYPOINT ["dotnet", "NetworkScanner.Agent.dll"]
CMD ["--data", "/data"]
