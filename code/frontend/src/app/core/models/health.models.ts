export interface ClientHealthStatus {
  isHealthy: boolean;
  lastChecked: string;
  errorMessage: string | null;
  clientId: string;
  clientName: string;
}

export interface ArrHealthStatus {
  instanceId: string;
  instanceName: string;
  instanceType: string;
  isHealthy: boolean;
  lastChecked: string;
  errorMessage: string | null;
}

export interface HealthSnapshot {
  clients: Record<string, ClientHealthStatus>;
  arrs: Record<string, ArrHealthStatus>;
}
