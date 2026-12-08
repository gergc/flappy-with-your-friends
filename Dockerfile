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
# Leaderboard persistence: point this at a mounted volume to keep scores
# across container rebuilds (e.g. -v /mnt/user/appdata/flappy:/app/data).
ENV LEADERBOARD_FILE=/app/data/leaderboard.json
# Global chat history lives in the same volume (chat.json).
ENV CHAT_FILE=/app/data/chat.json
# Player accounts (hashed passwords + session tokens) in the same volume.
ENV ACCOUNTS_FILE=/app/data/accounts.json
# Competitive (Glicko-2) bird ratings in the same volume.
ENV RATINGS_FILE=/app/data/ratings.json
# All-time flap counter (main-menu plate) in the same volume.
ENV FLAPS_FILE=/app/data/flaps.json
ENV GAMEPLAY_FILE=/app/data/gameplay.json
EXPOSE 8080
ENTRYPOINT ["dotnet", "FlappyServer.dll"]
