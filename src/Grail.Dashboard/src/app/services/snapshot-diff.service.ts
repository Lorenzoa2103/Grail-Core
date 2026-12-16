import { Injectable } from '@angular/core';
import {
  DiffChangeItem,
  SnapshotDiffSummary,
  SystemSnapshot,
} from '../models/backend.models';

/**
 * Client-side diff engine comparing two decrypted SystemSnapshot objects.
 * Mirrors SnapshotDiffEngine.cs: excludes volatile fields (uptime_minutes, available_memory_mb)
 * and surfaces relevant changes across hardware, Windows build, apps, services, drivers, disks,
 * network interfaces, and recent errors.
 */
@Injectable({ providedIn: 'root' })
export class SnapshotDiffService {
  compare(from: SystemSnapshot, to: SystemSnapshot): SnapshotDiffSummary {
    const items: DiffChangeItem[] = [];

    this.compareHardware(from, to, items);
    this.compareWindowsBuild(from, to, items);
    this.compareApps(from, to, items);
    this.compareServices(from, to, items);
    this.compareDrivers(from, to, items);
    this.compareDisks(from, to, items);
    this.compareNetwork(from, to, items);
    this.compareRecentErrors(from, to, items);

    let addedCount = 0;
    let removedCount = 0;
    let changedCount = 0;
    for (const item of items) {
      if (item.kind === 'added') addedCount++;
      else if (item.kind === 'removed') removedCount++;
      else changedCount++;
    }

    return {
      fromSnapshotId: from.snapshot_id,
      toSnapshotId: to.snapshot_id,
      fromCapturedUtc: from.captured_utc,
      toCapturedUtc: to.captured_utc,
      totalChanges: items.length,
      addedCount,
      removedCount,
      changedCount,
      items,
    };
  }

  private compareHardware(from: SystemSnapshot, to: SystemSnapshot, out: DiffChangeItem[]): void {
    const a = from.hardware;
    const b = to.hardware;
    if (a.cpu_name !== b.cpu_name) {
      out.push({
        section: 'Hardware',
        kind: 'changed',
        name: 'CPU',
        detail: `${a.cpu_name} -> ${b.cpu_name}`,
      });
    }
    if (a.total_memory_mb !== b.total_memory_mb) {
      out.push({
        section: 'Hardware',
        kind: 'changed',
        name: 'RAM totale',
        detail: `${a.total_memory_mb ?? 'n/d'} MB -> ${b.total_memory_mb ?? 'n/d'} MB`,
      });
    }
    const gpusA = (a.gpus ?? []).join(', ');
    const gpusB = (b.gpus ?? []).join(', ');
    if (gpusA !== gpusB) {
      out.push({
        section: 'Hardware',
        kind: 'changed',
        name: 'GPU',
        detail: `${gpusA || 'nessuna'} -> ${gpusB || 'nessuna'}`,
      });
    }
  }

  private compareWindowsBuild(from: SystemSnapshot, to: SystemSnapshot, out: DiffChangeItem[]): void {
    const a = from.windows_build;
    const b = to.windows_build;
    const buildA = `${a.product_name} ${a.display_version} (${a.current_build}.${a.ubr ?? 0})`;
    const buildB = `${b.product_name} ${b.display_version} (${b.current_build}.${b.ubr ?? 0})`;
    if (buildA !== buildB) {
      out.push({
        section: 'Windows Build',
        kind: 'changed',
        name: 'Versione OS',
        detail: `${buildA} -> ${buildB}`,
      });
    }
  }

  private compareApps(from: SystemSnapshot, to: SystemSnapshot, out: DiffChangeItem[]): void {
    const mapA = new Map((from.installed_apps ?? []).map((x) => [x.name.toLowerCase(), x]));
    const mapB = new Map((to.installed_apps ?? []).map((x) => [x.name.toLowerCase(), x]));

    for (const [key, appB] of mapB) {
      const appA = mapA.get(key);
      if (!appA) {
        out.push({
          section: 'App installate',
          kind: 'added',
          name: appB.name,
          detail: `Installata v${appB.version || 'n/d'} (${appB.publisher || 'n/d'})`,
        });
      } else if (appA.version !== appB.version) {
        out.push({
          section: 'App installate',
          kind: 'changed',
          name: appB.name,
          detail: `Versione ${appA.version || 'n/d'} -> ${appB.version || 'n/d'}`,
        });
      }
    }

    for (const [key, appA] of mapA) {
      if (!mapB.has(key)) {
        out.push({
          section: 'App installate',
          kind: 'removed',
          name: appA.name,
          detail: `Rimossa (era v${appA.version || 'n/d'})`,
        });
      }
    }
  }

  private compareServices(from: SystemSnapshot, to: SystemSnapshot, out: DiffChangeItem[]): void {
    const mapA = new Map((from.services ?? []).map((x) => [x.name.toLowerCase(), x]));
    const mapB = new Map((to.services ?? []).map((x) => [x.name.toLowerCase(), x]));

    for (const [key, svcB] of mapB) {
      const svcA = mapA.get(key);
      if (!svcA) {
        out.push({
          section: 'Servizi',
          kind: 'added',
          name: svcB.name,
          detail: `Aggiunto (${svcB.status}, ${svcB.start_type})`,
        });
      } else if (svcA.status !== svcB.status || svcA.start_type !== svcB.start_type) {
        out.push({
          section: 'Servizi',
          kind: 'changed',
          name: svcB.name,
          detail: `${svcA.status}/${svcA.start_type} -> ${svcB.status}/${svcB.start_type}`,
        });
      }
    }

    for (const [key, svcA] of mapA) {
      if (!mapB.has(key)) {
        out.push({
          section: 'Servizi',
          kind: 'removed',
          name: svcA.name,
          detail: `Rimosso (era ${svcA.status})`,
        });
      }
    }
  }

  private compareDrivers(from: SystemSnapshot, to: SystemSnapshot, out: DiffChangeItem[]): void {
    const mapA = new Map((from.drivers ?? []).map((x) => [x.name.toLowerCase(), x]));
    const mapB = new Map((to.drivers ?? []).map((x) => [x.name.toLowerCase(), x]));

    for (const [key, drvB] of mapB) {
      const drvA = mapA.get(key);
      if (!drvA) {
        out.push({
          section: 'Driver',
          kind: 'added',
          name: drvB.name,
          detail: `Aggiunto (${drvB.status}, ${drvB.start_type})`,
        });
      } else if (drvA.status !== drvB.status || drvA.start_type !== drvB.start_type) {
        out.push({
          section: 'Driver',
          kind: 'changed',
          name: drvB.name,
          detail: `${drvA.status}/${drvA.start_type} -> ${drvB.status}/${drvB.start_type}`,
        });
      }
    }

    for (const [key, drvA] of mapA) {
      if (!mapB.has(key)) {
        out.push({
          section: 'Driver',
          kind: 'removed',
          name: drvA.name,
          detail: `Rimosso (era ${drvA.status})`,
        });
      }
    }
  }

  private compareDisks(from: SystemSnapshot, to: SystemSnapshot, out: DiffChangeItem[]): void {
    const mapA = new Map((from.disks ?? []).map((x) => [x.name.toLowerCase(), x]));
    const mapB = new Map((to.disks ?? []).map((x) => [x.name.toLowerCase(), x]));

    for (const [key, diskB] of mapB) {
      const diskA = mapA.get(key);
      if (!diskA) {
        out.push({
          section: 'Dischi',
          kind: 'added',
          name: diskB.name,
          detail: `${diskB.total_gb.toFixed(1)} GB (${diskB.used_percent.toFixed(1)}% usato)`,
        });
      } else {
        const freeDelta = diskB.free_gb - diskA.free_gb;
        const pctDelta = diskB.used_percent - diskA.used_percent;
        if (Math.abs(freeDelta) >= 0.5 || Math.abs(pctDelta) >= 1) {
          const sign = freeDelta >= 0 ? '+' : '';
          out.push({
            section: 'Dischi',
            kind: 'changed',
            name: diskB.name,
            detail: `Spazio libero ${diskA.free_gb.toFixed(1)} GB -> ${diskB.free_gb.toFixed(1)} GB (${sign}${freeDelta.toFixed(1)} GB, uso ${diskB.used_percent.toFixed(1)}%)`,
          });
        }
      }
    }

    for (const [key, diskA] of mapA) {
      if (!mapB.has(key)) {
        out.push({
          section: 'Dischi',
          kind: 'removed',
          name: diskA.name,
          detail: `Disco non più presente (era ${diskA.total_gb.toFixed(1)} GB)`,
        });
      }
    }
  }

  private compareNetwork(from: SystemSnapshot, to: SystemSnapshot, out: DiffChangeItem[]): void {
    const mapA = new Map((from.network ?? []).map((x) => [x.name.toLowerCase(), x]));
    const mapB = new Map((to.network ?? []).map((x) => [x.name.toLowerCase(), x]));

    for (const [key, netB] of mapB) {
      const netA = mapA.get(key);
      if (!netA) {
        out.push({
          section: 'Rete',
          kind: 'added',
          name: netB.name,
          detail: `Aggiunta (${netB.operational_status})`,
        });
      } else {
        const ipsA = (netA.ip_addresses ?? []).join(', ');
        const ipsB = (netB.ip_addresses ?? []).join(', ');
        if (netA.operational_status !== netB.operational_status || ipsA !== ipsB) {
          out.push({
            section: 'Rete',
            kind: 'changed',
            name: netB.name,
            detail: `${netA.operational_status} [${ipsA || '-'}] -> ${netB.operational_status} [${ipsB || '-'}]`,
          });
        }
      }
    }

    for (const [key, netA] of mapA) {
      if (!mapB.has(key)) {
        out.push({
          section: 'Rete',
          kind: 'removed',
          name: netA.name,
          detail: `Rimossa (era ${netA.operational_status})`,
        });
      }
    }
  }

  private compareRecentErrors(from: SystemSnapshot, to: SystemSnapshot, out: DiffChangeItem[]): void {
    const keyOf = (e: { log_name: string; event_id: number; source: string; time_utc: string }) =>
      `${e.log_name}|${e.event_id}|${e.source}|${e.time_utc}`;
    const existing = new Set((from.recent_errors ?? []).map(keyOf));

    for (const err of to.recent_errors ?? []) {
      if (!existing.has(keyOf(err))) {
        out.push({
          section: 'Errori Event Log',
          kind: 'added',
          name: `${err.log_name} #${err.event_id} (${err.source})`,
          detail: `[${err.level}] ${err.message}`,
        });
      }
    }
  }
}

