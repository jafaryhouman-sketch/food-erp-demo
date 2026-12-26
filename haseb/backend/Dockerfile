# تصویر API حاسب (توسعه و تولید هر دو از همین فایل ساخته می‌شوند؛
# تفاوت محیط با ASPNETCORE_ENVIRONMENT در compose است).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# اول فقط فایل پروژه کپی می‌شود تا لایه‌ی restore کش شود.
COPY Haseb.Api/Haseb.Api.csproj Haseb.Api/
RUN dotnet restore Haseb.Api/Haseb.Api.csproj
COPY Haseb.Api/ Haseb.Api/
RUN dotnet publish Haseb.Api/Haseb.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
# curl فقط برای healthcheck کانتینر (GET /health/ready) لازم است؛
# تصویر پایه‌ی ASP.NET Core ابزار HTTP ندارد.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish .
# کاربر غیر-root داخلی تصویر دات‌نت (uid 1654).
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Haseb.Api.dll"]
