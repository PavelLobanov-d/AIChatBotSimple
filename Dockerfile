FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY AIChatBotSimple.csproj ./
RUN dotnet restore

COPY . ./
RUN dotnet publish AIChatBotSimple.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:9.0 AS runtime
WORKDIR /app

# Корневые сертификаты Минцифры нужны для GigaChat
COPY certs/russian_trusted_root_ca_pem.crt certs/russian_trusted_sub_ca_pem.crt /tmp/certs/

RUN mkdir -p /usr/local/share/ca-certificates \
 && tr -d '\r' < /tmp/certs/russian_trusted_root_ca_pem.crt \
      > /usr/local/share/ca-certificates/russian_trusted_root_ca.crt \
 && tr -d '\r' < /tmp/certs/russian_trusted_sub_ca_pem.crt \
      > /usr/local/share/ca-certificates/russian_trusted_sub_ca.crt \
 && update-ca-certificates \
 && rm -rf /tmp/certs

COPY --from=build /app ./

ENV DOTNET_NOLOGO=1 \
    DOTNET_EnableDiagnostics=0

ENTRYPOINT ["dotnet", "AIChatBotSimple.dll"]
