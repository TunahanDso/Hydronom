import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// Hydronom Ops için Vite yapılandırması (P07-06: güvenli loopback varsayılanı)
const bindHost = process.env.HYDRONOM_WEB_HOST || "127.0.0.1";

export default defineConfig({
    plugins: [react()],
    server: {
        port: 5173,
        host: bindHost
    }
});
