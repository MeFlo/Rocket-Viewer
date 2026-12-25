FROM node:24-bookworm-slim
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --omit=dev
COPY --chown=node:node src/ ./src/
COPY --chown=node:node updates/ ./updates/
USER node
EXPOSE 8080
CMD ["node", "src/server.mjs"]
