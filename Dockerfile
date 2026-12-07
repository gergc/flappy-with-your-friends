# Flappy With Your Friends — single container: web client + WebSocket lobby server.
# Build from the flappy-exe directory:  docker build -t flappy .
# Run:  docker run -d --name flappy -p 8080:8080 flappy
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY FlappyCore/FlappyCore.csproj FlappyCore/
COPY FlappyServer/FlappyServer.csproj FlappyServer/
RUN dotnet restore FlappyServer/FlappyServer.csproj
COPY . .
RUN dotnet publish FlappyServer/FlappyServer.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV PORT=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "FlappyServer.dll"]