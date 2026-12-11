# Estágio de build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY *.csproj ./
RUN dotnet restore

COPY . ./
RUN dotnet publish -c Release -o /app/out

# Estágio final (o projeto é net10.0)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/out .

# O dashboard escuta apenas em 127.0.0.1:8888; em container isso exige
# mapeamento explícito e não deve ser exposto publicamente.
ENV ASPNETCORE_URLS=http://127.0.0.1:8888
EXPOSE 8888

ENTRYPOINT ["dotnet", "RoboTrader.dll"]
