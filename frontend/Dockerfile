# syntax=docker/dockerfile:1
# Builds the web app and serves it from Nginx, which also proxies /api to the Finance API.
# Build from the repository root: docker build -f frontend/Dockerfile .
FROM node:22-alpine AS build
WORKDIR /app
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
RUN npm run build

FROM nginx:1.29-alpine
COPY deploy/nginx/default.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
# Writes /config.json (OpenID Connect settings) and the CSP from the environment at start-up.
COPY --chmod=755 deploy/nginx/40-ecosys-config.sh /docker-entrypoint.d/40-ecosys-config.sh
ENV OIDC_AUTHORITY="" OIDC_CLIENT_ID="" OIDC_SCOPE="openid profile offline_access" DEV_SIGN_IN="false"
