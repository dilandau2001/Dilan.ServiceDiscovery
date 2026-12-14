#See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.
# Run this command from sln directory: docker build -t dilansd .
# The image has no passwords nor certificates: everything is configured from the web and kept in /data.

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
# web http, web https, gRPC
EXPOSE 5294 5295 6000
# The ports come from appsettings (HttpPort/HttpsPort), not from the image default 8080.
ENV ASPNETCORE_HTTP_PORTS=""
# Settings saved from the web, certificates and keys of the sessions. Mount a volume here to keep them when the
# container is replaced by a new version. Without it Docker creates one without name, lost with the container.
ENV SettingsFolder=/data
RUN mkdir -p /data && chown -R $APP_UID /data && chmod 700 /data
VOLUME /data
# The image has no curl.
HEALTHCHECK --interval=15s --timeout=5s --retries=3 --start-period=20s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/5294 && printf 'GET /healthz HTTP/1.0\\r\\n\\r\\n' >&3 && grep -q '200 OK' <&3"]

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
