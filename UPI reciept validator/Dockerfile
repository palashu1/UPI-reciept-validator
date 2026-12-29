# Build Stage
ARG REGISTRY=mcr.microsoft
ARG TLD=com
FROM ${REGISTRY}.${TLD}/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore
RUN dotnet publish -c Release -o /app/publish

# Runtime Stage
ARG REGISTRY=mcr.microsoft
ARG TLD=com
FROM ${REGISTRY}.${TLD}/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# Install Tesseract & Leptonica native Linux libraries
RUN apt-get update && apt-get install -y \
    tesseract-ocr \
    libtesseract-dev \
    libleptonica-dev \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .
COPY tessdata ./tessdata

# Create x64 directory and symlink Linux .so files where Tesseract NuGet expects them
RUN mkdir -p /app/x64 \
    && ln -sf $(find /usr/lib -name "liblept.so.*" | head -n 1) /app/x64/libleptonica-1.82.0.so \
    && ln -sf $(find /usr/lib -name "libtesseract.so.*" | head -n 1) /app/x64/libtesseract50.so \
    && ln -sf $(find /usr/lib -name "liblept.so.*" | head -n 1) /app/libleptonica-1.82.0.so \
    && ln -sf $(find /usr/lib -name "libtesseract.so.*" | head -n 1) /app/libtesseract50.so

ENV LD_LIBRARY_PATH="/app:/app/x64:/usr/lib/x86_64-linux-gnu"
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "UPI reciept validator.dll"]