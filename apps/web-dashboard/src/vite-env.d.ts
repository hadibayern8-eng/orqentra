/// <reference types="vite/client" />

interface ImportMetaEnv {
  readonly VITE_ORQENTRA_API_URL: string;
  readonly VITE_ORQENTRA_ORGANIZATION_ID: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
