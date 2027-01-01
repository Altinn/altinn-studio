import type { Build } from 'app-shared/types/Build';
import type { ReleaseAppStatus } from 'app-shared/types/AppStatus';

export interface AppRelease {
  id: string;
  tagName: string;
  name: string;
  body: string;
  app: string;
  org: string;
  targetCommitish: string;
  branch?: string;
  buildInputs?: AppReleaseBuildInputs;
  appStatus?: ReleaseAppStatus;
  createdBy: string;
  created: string;
  build: Build;
}

export interface AppReleaseBuildInputs {
  maskinportenScopes?: string[];
}
