FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY SupportChat.slnx ./
COPY src/SupportChat.Contracts/SupportChat.Contracts.csproj src/SupportChat.Contracts/
COPY src/SupportChat.Data/SupportChat.Data.csproj src/SupportChat.Data/
COPY src/SupportChat.HistoryWorker/SupportChat.HistoryWorker.csproj src/SupportChat.HistoryWorker/

RUN dotnet restore src/SupportChat.HistoryWorker/SupportChat.HistoryWorker.csproj

COPY src/SupportChat.Contracts/ src/SupportChat.Contracts/
COPY src/SupportChat.Data/ src/SupportChat.Data/
COPY src/SupportChat.HistoryWorker/ src/SupportChat.HistoryWorker/

RUN dotnet publish src/SupportChat.HistoryWorker/SupportChat.HistoryWorker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "SupportChat.HistoryWorker.dll"]
