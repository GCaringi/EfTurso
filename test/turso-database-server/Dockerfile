# Test server for Turso Database. See server.mjs.
FROM node:24-slim
WORKDIR /app
COPY package.json ./
# --ignore-scripts: the engine is a prebuilt binary, no package has to run code while it is installed.
RUN npm install --ignore-scripts --no-audit --no-fund
COPY server.mjs ./
CMD ["node", "server.mjs"]
