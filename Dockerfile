# Runtime image for the API and the CPanel (production on Azure Container Apps).
# The pipeline builds and tests first, then copies the `dotnet publish` output in here,
# so nothing is compiled inside Docker.
#
#   docker build --build-arg APP_DLL=PhysicianBooking.API.dll    -t apptbk-api    out/api    -f Dockerfile
#   docker build --build-arg APP_DLL=PhysicianBooking.CPanel.dll -t apptbk-cpanel out/cpanel -f Dockerfile
#
# Settings (connection string, EmailJS, CORS) come from Container App environment variables / secrets.
FROM mcr.microsoft.com/dotnet/aspnet:10.0

ARG APP_DLL
ENV APP_DLL=${APP_DLL} \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_RUNNING_IN_CONTAINER=true

WORKDIR /app
COPY . .

# Run as the image's built-in non-root user
USER $APP_UID
EXPOSE 8080

ENTRYPOINT ["sh", "-c", "exec dotnet \"$APP_DLL\""]
