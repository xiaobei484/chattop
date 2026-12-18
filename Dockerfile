FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# 先只拷贝工程文件，让 restore 走缓存
COPY src/ChatTop.Shared/ChatTop.Shared.csproj src/ChatTop.Shared/
COPY src/ChatTop.Server/ChatTop.Server.csproj src/ChatTop.Server/
RUN dotnet restore src/ChatTop.Server/ChatTop.Server.csproj

COPY src/ src/
RUN dotnet publish src/ChatTop.Server/ChatTop.Server.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .

ENV ASPNETCORE_URLS=http://0.0.0.0:10000
EXPOSE 10000

ENTRYPOINT ["dotnet", "ChatTop.Server.dll"]
