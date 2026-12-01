# Stage 1: Build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj each layer
COPY ["src/Ewallet.Mvc/Ewallet.Mvc.csproj", "src/Ewallet.Mvc/"]
COPY ["src/Ewallet.Application/Ewallet.Application.csproj", "src/Ewallet.Application/"]
COPY ["src/Ewallet.Infrastructure/Ewallet.Infrastructure.csproj", "src/Ewallet.Infrastructure/"]
COPY ["src/Ewallet.Domain/Ewallet.Domain.csproj", "src/Ewallet.Domain/"]

RUN dotnet restore "src/Ewallet.Mvc/Ewallet.Mvc.csproj"

# Copy source code and publish
COPY . .
WORKDIR "/src/src/Ewallet.Mvc"
RUN dotnet publish "Ewallet.Mvc.csproj" -c Release -o /app/publish /p:UseAppHost=false

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Ewallet.Mvc.dll"]