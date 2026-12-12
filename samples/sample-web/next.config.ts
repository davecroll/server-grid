import type { NextConfig } from 'next';

/** ASP.NET API base URL (set by the Aspire AppHost). Read when the dev server starts / at build time for rewrites. */
const apiUrl = (process.env.API_URL || 'http://localhost:5100').replace(/\/+$/, '');

const nextConfig: NextConfig = {
  // Aspire's AddNextJsApp publishes a container from the standalone output.
  output: 'standalone',
  // The package ships TypeScript sources (no build step yet).
  transpilePackages: ['@servergrid/ag-grid'],
  async rewrites() {
    // The browser calls same-origin /api/grids/*; Next proxies to the API, so no CORS is needed.
    return [{ source: '/api/grids/:path*', destination: `${apiUrl}/api/grids/:path*` }];
  },
};

export default nextConfig;
