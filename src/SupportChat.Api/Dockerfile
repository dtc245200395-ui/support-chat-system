FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY SupportChat.slnx ./
COPY src/SupportChat.Contracts/SupportChat.Contracts.csproj src/SupportChat.Contracts/
COPY src/SupportChat.Data/SupportChat.Data.csproj src/SupportChat.Data/
COPY src/SupportChat.Api/SupportChat.Api.csproj src/SupportChat.Api/

RUN dotnet restore src/SupportChat.Api/SupportChat.Api.csproj

COPY src/SupportChat.Contracts/ src/SupportChat.Contracts/
COPY src/SupportChat.Data/ src/SupportChat.Data/
COPY src/SupportChat.Api/ src/SupportChat.Api/

RUN dotnet publish src/SupportChat.Api/SupportChat.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "SupportChat.Api.dll"]
