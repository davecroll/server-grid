'use client';

import { ModuleRegistry } from 'ag-grid-community';
import { AllEnterpriseModule, LicenseManager } from 'ag-grid-enterprise';

let modulesRegistered = false;
let appliedLicenseKey: string | undefined;

/**
 * Registers AG Grid Community + Enterprise modules once per page and, if given, sets the license key.
 * Safe to call repeatedly (e.g. at module scope of every client component). Without a key Enterprise features
 * still work, with a watermark and a console message.
 */
export function registerServerGridModules(licenseKey?: string | null): void {
  if (!modulesRegistered) {
    ModuleRegistry.registerModules([AllEnterpriseModule]);
    modulesRegistered = true;
  }
  const key = licenseKey?.trim();
  if (key && key !== appliedLicenseKey) {
    LicenseManager.setLicenseKey(key);
    appliedLicenseKey = key;
  }
}
