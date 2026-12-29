import type { NextConfig } from "next"

const api = process.env.API_URL ?? "http://localhost:5080"
const isDev = process.env.NODE_ENV === "development"

// Next.js puts small scripts inside the page, so inline scripts must be allowed.
const contentRules = [
  "default-src 'self'",
  `script-src 'self' 'unsafe-inline'${isDev ? " 'unsafe-eval'" : ""}`,
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data: blob:",
  "connect-src 'self' ws: wss:",
  "frame-ancestors 'none'",
  "base-uri 'self'",
  "form-action 'self'",
].join("; ")

const nextConfig: NextConfig = {
  poweredByHeader: false,
  // The browser only talks to this site, so the login cookie never has to cross sites.
  rewrites: async () => [
    { source: "/api/:path*", destination: `${api}/api/:path*` },
    { source: "/hubs/:path*", destination: `${api}/hubs/:path*` },
    // Payment providers call these.
    { source: "/webhooks/:path*", destination: `${api}/webhooks/:path*` },
  ],
  headers: async () => [
    {
      source: "/((?!api/|hubs/|webhooks/).*)",
      headers: [
        { key: "Content-Security-Policy", value: contentRules },
        { key: "X-Content-Type-Options", value: "nosniff" },
        { key: "X-Frame-Options", value: "DENY" },
        // Reset and invite links carry secrets, so never pass the address on.
        { key: "Referrer-Policy", value: "same-origin" },
        { key: "Permissions-Policy", value: "camera=(self), microphone=(), geolocation=()" },
      ],
    },
  ],
}

export default nextConfig
