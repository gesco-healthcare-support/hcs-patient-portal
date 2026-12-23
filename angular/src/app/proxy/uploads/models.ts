
export interface LargeUploadsSetInput {
  enabled?: boolean;
  maxMegabytes?: number;
}

export interface LargeUploadsStateDto {
  officeId?: string;
  enabled?: boolean;
  maxMegabytes?: number;
}
