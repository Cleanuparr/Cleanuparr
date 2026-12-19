import { DownloadClientAuthField, DownloadClientCapability, DownloadClientType, DownloadClientTypeName, HttpAuthType } from './enums';

export interface ClientConfig {
  enabled: boolean;
  id: string;
  name: string;
  type: DownloadClientType;
  typeName: DownloadClientTypeName;
  host: string;
  username: string;
  password?: string;
  apiKey?: string;
  httpAuthType: HttpAuthType;
  httpAuthUsername?: string;
  httpAuthPassword?: string;
  urlBase: string;
  externalUrl?: string;
  useFloodTags: boolean;
  downloadDirectorySource?: string | null;
  downloadDirectoryTarget?: string | null;
}

export interface DownloadClientConfig {
  clients: ClientConfig[];
}

export interface CreateDownloadClientDto {
  enabled: boolean;
  name: string;
  typeName: DownloadClientTypeName;
  host?: string;
  username?: string;
  password?: string;
  apiKey?: string;
  httpAuthType: HttpAuthType;
  httpAuthUsername?: string;
  httpAuthPassword?: string;
  urlBase?: string;
  externalUrl?: string;
  useFloodTags?: boolean;
  downloadDirectorySource?: string | null;
  downloadDirectoryTarget?: string | null;
}

export interface UpdateDownloadClientDto {
  enabled: boolean;
  name: string;
  typeName: DownloadClientTypeName;
  host?: string;
  username?: string;
  password?: string;
  apiKey?: string;
  httpAuthType: HttpAuthType;
  httpAuthUsername?: string;
  httpAuthPassword?: string;
  urlBase?: string;
  externalUrl?: string;
  useFloodTags?: boolean;
  downloadDirectorySource?: string | null;
  downloadDirectoryTarget?: string | null;
}

export interface TestDownloadClientRequest {
  typeName: DownloadClientTypeName;
  host?: string;
  username?: string;
  password?: string;
  apiKey?: string;
  httpAuthType: HttpAuthType;
  httpAuthUsername?: string;
  httpAuthPassword?: string;
  urlBase?: string;
  clientId?: string;
}

export interface TestConnectionResult {
  message: string;
  responseTime?: number;
}

/** What a download client type's connection form needs and what its service can do. */
export interface DownloadClientTypeInfo {
  typeName: DownloadClientTypeName;
  authFields: DownloadClientAuthField[];
  capabilities: DownloadClientCapability[];
  supportsHttpAuth: boolean;
}

export interface DownloadClientTypesResponse {
  types: DownloadClientTypeInfo[];
}
