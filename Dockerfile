# Flappy With Your Friends — single container: web client + WebSocket lobby server.
# Build from the flappy-exe directory:  docker build -t flappy .
# Run with FLAPPY_POSTGRES as described in README-unraid.md.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY FlappyCore/FlappyCore.csproj FlappyCore/
COPY FlappyServer/FlappyServer.csproj FlappyServer/
RUN dotnet restore FlappyServer/FlappyServer.csproj
COPY . .
ARG SOURCE_REVISION_ID
RUN dotnet publish FlappyServer/FlappyServer.csproj -c Release -o /app --no-restore \
    ${SOURCE_REVISION_ID:+-p:SourceRevisionId="$SOURCE_REVISION_ID"}

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ARG APP_VERSION
ENV APP_VERSION=$APP_VERSION
ENV PORT=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "FlappyServer.dll"]
