import { ConfigStateService } from '@abp/ng.core';
import { Injectable, inject } from '@angular/core';
import {
  LARGE_FILES_ENABLED_SETTING,
  LARGE_FILES_MAX_MEGABYTES_SETTING,
  LargeUploadSettings,
  UploadRouteChoice,
  chooseUploadRoute,
  uploadLimitBytes,
} from './document-upload-routing';

/**
 * Reads the office's large-upload settings from the application configuration, which the app loads once at
 * start (so a switch flipped while a page is open applies after a reload; the server protects either way).
 * Any failure to read them is the same as the switch being off.
 */
@Injectable({ providedIn: 'root' })
export class UploadPolicyService {
  private readonly config = inject(ConfigStateService);

  settings(): LargeUploadSettings {
    try {
      return {
        enabled: this.config.getSetting(LARGE_FILES_ENABLED_SETTING),
        maxMegabytes: this.config.getSetting(LARGE_FILES_MAX_MEGABYTES_SETTING),
      };
    } catch {
      return { enabled: undefined, maxMegabytes: undefined };
    }
  }

  choose(fileSize: number): UploadRouteChoice {
    return chooseUploadRoute(fileSize, this.settings());
  }

  limitBytes(): number {
    return uploadLimitBytes(this.settings());
  }
}
