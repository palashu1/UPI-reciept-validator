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
    && ln -s /usr/lib/x86_64-linux-gnu/liblept.so.5 /usr/lib/x86_64-linux-gnu/libleptonica-1.82.0.so || true \
    && ln -s /usr/lib/x86_64-linux-gnu/libtesseract.so.5 /usr/lib/x86_64-linux-gnu/libtesseract50.so || true \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .
COPY tessdata ./tessdata

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "UPI reciept validator.dll"]
