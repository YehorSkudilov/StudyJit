# The web admin: a static Next.js export served by nginx. It builds the shared admin web from AppSkeleton (src/kit, see
# scripts/kit.mjs), which comes in as the "appskeleton" build context (docker-compose.yml):
#   docker build --build-context appskeleton=../../AppSkeleton -t studyjit-admin-web StudyJit.AdminWeb
FROM node:24-alpine AS build
WORKDIR /app

COPY --from=appskeleton Web /appskeleton/Web
ENV APPSKELETON_DIR=/appskeleton

COPY package.json package-lock.json ./
COPY scripts ./scripts
RUN npm ci

COPY . .

# The API it signs in to and calls, baked in at build time (see src/lib/api.ts).
ARG NEXT_PUBLIC_API_URL
ENV NEXT_TELEMETRY_DISABLED=1
RUN npm run build

FROM nginx:1.31-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/out /usr/share/nginx/html
EXPOSE 80
