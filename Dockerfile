# 前端：从公开前端仓取指定提交构建静态产物；CI 传入 main 的 sha 钉版本。
FROM node:24 AS frontend
ARG FRONTEND_SHA=main
RUN git clone https://github.com/DXkumaTeam/lemonkuma-frontend.git /frontend \
    && git -C /frontend checkout "$FRONTEND_SHA"
WORKDIR /frontend
RUN npm ci && BASE_PATH=/v1 npm run build

# 构建：自包含单文件发布，产物与运行时镜像解耦。
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Lemonkuma.Prober.csproj src/
RUN dotnet restore src/Lemonkuma.Prober.csproj -r linux-x64
COPY src/ src/
RUN dotnet publish src/Lemonkuma.Prober.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishSingleFile=true -o /out

# 运行：runtime-deps 已含自包含产物需要的原生库；curl 只服务于健康检查。
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --chown=app:app --from=build /out .
COPY --chown=app:app --from=frontend /frontend/build ./wwwroot
RUN mkdir -p /app/keys && chown app:app /app/keys

USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=3s --start-period=20s \
    CMD curl -fsS http://localhost:8080/health || exit 1
ENTRYPOINT ["./Lemonkuma.Prober"]
