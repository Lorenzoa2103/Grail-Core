import { TestBed } from '@angular/core/testing';
import { SystemSnapshot } from '../models/backend.models';
import { SnapshotDiffService } from './snapshot-diff.service';

describe('SnapshotDiffService', () => {
  let service: SnapshotDiffService;

  const baseSnapshot: SystemSnapshot = {
    schema_version: '1.0',
    snapshot_id: 'snap-1',
    captured_utc: '2026-12-16T08:00:00Z',
    app_version: '0.1.0',
    redacted: true,
    hardware: {
      cpu_name: 'CPU A',
      architecture: 'X64',
      logical_processors: 8,
      total_memory_mb: 16384,
      available_memory_mb: 8000,
      gpus: ['GPU 1'],
    },
    windows_build: {
      os_description: 'Windows 11',
      product_name: 'Windows 11 Pro',
      edition_id: 'Professional',
      display_version: '24H2',
      current_build: '26100',
      ubr: 1,
      os_version: '10.0.26100',
      uptime_minutes: 10,
    },
    drivers: [],
    installed_apps: [
      { name: 'Git', version: '2.46.0', publisher: 'Git', install_date: null },
      { name: 'OldTool', version: '1.0.0', publisher: 'Vendor', install_date: null },
    ],
    services: [{ name: 'wuauserv', display_name: 'Windows Update', status: 'Stopped', start_type: 'Manual' }],
    network: [],
    disks: [{ name: 'C:\\', drive_type: 'Fixed', format: 'NTFS', total_gb: 500, free_gb: 200, used_percent: 60 }],
    recent_errors: [],
  };

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(SnapshotDiffService);
  });

  it('ignores volatile fields (uptime_minutes, available_memory_mb) when nothing else changed', () => {
    const next: SystemSnapshot = {
      ...baseSnapshot,
      snapshot_id: 'snap-2',
      hardware: { ...baseSnapshot.hardware, available_memory_mb: 4000 },
      windows_build: { ...baseSnapshot.windows_build, uptime_minutes: 999 },
    };

    const diff = service.compare(baseSnapshot, next);
    expect(diff.totalChanges).toBe(0);
  });

  it('detects added, removed, and modified items across sections', () => {
    const next: SystemSnapshot = {
      ...baseSnapshot,
      snapshot_id: 'snap-2',
      installed_apps: [
        { name: 'Git', version: '2.47.0', publisher: 'Git', install_date: null },
        { name: 'VSCode', version: '1.96.0', publisher: 'Microsoft', install_date: null },
      ],
      services: [{ name: 'wuauserv', display_name: 'Windows Update', status: 'Running', start_type: 'Manual' }],
      disks: [{ name: 'C:\\', drive_type: 'Fixed', format: 'NTFS', total_gb: 500, free_gb: 190, used_percent: 62 }],
      recent_errors: [
        {
          log_name: 'System',
          time_utc: '2026-12-16T09:00:00Z',
          level: 'Error',
          source: 'Disk',
          event_id: 7,
          message: 'Bad block detected',
        },
      ],
    };

    const diff = service.compare(baseSnapshot, next);
    expect(diff.addedCount).toBe(2); // VSCode + recent error
    expect(diff.removedCount).toBe(1); // OldTool
    expect(diff.changedCount).toBe(3); // Git version + wuauserv + C:\ disk
    expect(diff.totalChanges).toBe(6);
  });
});

