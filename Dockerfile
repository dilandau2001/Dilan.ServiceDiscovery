#See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.
# Run this command from sln directory: docker build -t dilansd .
# The certificate is NOT part of the image: mount it at run time (see docker-compose.yml).

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
# web http, web https, gRPC
EXPOSE 5294 5295 6000
# The ports come from appsettings (HttpPort/HttpsPort), not from the image default 8080.
ENV ASPNETCORE_HTTP_PORTS=""
# Owned by the app user so a volume mounted here keeps the data protection keys between restarts.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R $APP_UID /home/app/.aspnet
# Settings saved from the web, mount a volume here to keep them.
RUN mkdir -p /app/web-settings && chown -R $APP_UID /app/web-settings

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["Src/BlazorServer/Dilan.GrpcServiceDiscovery.BlazorServer.csproj", "Src/BlazorServer/"]
COPY ["Src/Grpc/Dilan.GrpcServiceDiscovery.Grpc.csproj", "Src/Grpc/"]
RUN dotnet restore "Src/BlazorServer/Dilan.GrpcServiceDiscovery.BlazorServer.csproj"
COPY . .
RUN dotnet publish "Src/BlazorServer/Dilan.GrpcServiceDiscovery.BlazorServer.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Dilan.GrpcServiceDiscovery.BlazorServer.dll"]
