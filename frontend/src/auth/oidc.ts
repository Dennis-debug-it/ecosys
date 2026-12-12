import { UserManager, WebStorageStateStore, type User } from "oidc-client-ts";

/**
 * Runtime settings, served as /config.json so one build runs in every environment. The container writes it at start-up
 * from OIDC_AUTHORITY, OIDC_CLIENT_ID and OIDC_SCOPE (deploy/nginx/40-ecosys-config.sh). Without an authority the app
 * offers only the Development sign-in.
 */
export interface AppConfig {
  oidcAuthority?: string;
  oidcClientId?: string;
  oidcScope?: string;
  devSignIn?: boolean;
}

let configPromise: Promise<AppConfig> | null = null;

export function loadConfig(): Promise<AppConfig> {
  configPromise ??= fetch("/config.json", { cache: "no-store" })
    .then((r) => (r.ok ? (r.json() as Promise<AppConfig>) : ({} as AppConfig)))
    .catch((): AppConfig => ({}))
    .then(
      (c): AppConfig => ({
        ...c,
        devSignIn: c.devSignIn ?? import.meta.env.DEV,
      }),
    );
  return configPromise;
}

export const CALLBACK_PATH = "/auth/callback";

let manager: UserManager | null = null;

/**
 * Authorization Code flow with PKCE, as a public client (no secret in the browser). Tokens live in session storage,
 * scoped to the tab; renewal uses the refresh token (rotated by the provider) before the access token expires.
 */
export function userManager(config: AppConfig): UserManager | null {
  if (!config.oidcAuthority || !config.oidcClientId) return null;
  manager ??= new UserManager({
    authority: config.oidcAuthority,
    client_id: config.oidcClientId,
    redirect_uri: `${window.location.origin}${CALLBACK_PATH}`,
    post_logout_redirect_uri: `${window.location.origin}/`,
    response_type: "code",
    scope: config.oidcScope ?? "openid profile offline_access",
    userStore: new WebStorageStateStore({ store: window.sessionStorage }),
    stateStore: new WebStorageStateStore({ store: window.sessionStorage }),
    automaticSilentRenew: true,
    accessTokenExpiringNotificationTimeInSeconds: 60,
    loadUserInfo: false,
    monitorSession: false,
  });
  return manager;
}

/** Where the user was going before the redirect to sign in, restricted to this app's own paths. */
export function returnPath(user: User | null | undefined): string {
  const state = user?.state as { returnTo?: unknown } | undefined;
  const to = typeof state?.returnTo === "string" ? state.returnTo : "/";
  return to.startsWith("/") && !to.startsWith("//") ? to : "/";
}
