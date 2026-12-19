import type { Metadata } from 'next';
import Link from 'next/link';
import type { ReactNode } from 'react';
import './globals.css';

export const metadata: Metadata = {
  title: 'ServerGrid examples · AG Grid',
  description: 'ServerGrid examples: AG Grid Enterprise (Server-Side Row Model) over a ServerGrid ASP.NET API',
};

export default function RootLayout({ children }: { children: ReactNode }) {
  return (
    <html lang="en">
      <body>
        <header className="site-header">
          <Link href="/" className="brand">
            ServerGrid examples
          </Link>
          <span className="tagline">React · AG Grid Server-Side Row Model</span>
        </header>
        <main className="site-main">{children}</main>
      </body>
    </html>
  );
}
