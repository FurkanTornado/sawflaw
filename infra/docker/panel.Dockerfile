ARG NODE_IMAGE=node:22-bookworm-slim
ARG NGINX_IMAGE=nginxinc/nginx-unprivileged:1.28-alpine
FROM ${NODE_IMAGE} AS build
WORKDIR /app
COPY src/admin/package.json src/admin/package-lock.json ./
RUN npm ci
COPY src/admin/ ./
RUN npm run build

FROM ${NGINX_IMAGE}
COPY --from=build /app/dist/ /usr/share/nginx/html/
COPY infra/docker/panel.conf.template /etc/nginx/sawflaw.conf.template
COPY infra/docker/panel-start.sh /usr/local/bin/panel-start.sh
USER 101:101
ENTRYPOINT ["/bin/sh", "/usr/local/bin/panel-start.sh"]
