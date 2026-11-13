FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY AIChatBotSimple.csproj ./
RUN dotnet restore

COPY . ./
RUN dotnet publish AIChatBotSimple.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:9.0 AS runtime
WORKDIR /app

COPY --from=build /app ./

ENV DOTNET_NOLOGO=1 \
    DOTNET_EnableDiagnostics=0

ENTRYPOINT ["dotnet", "AIChatBotSimple.dll"]
