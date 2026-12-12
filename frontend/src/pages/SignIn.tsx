import { useState } from "react";
import { useLocation } from "react-router";
import { api } from "../api/client";
import { useSession } from "../auth/session";
import { Button, Card, ErrorMessage, Field, Input } from "../components/ui";

/**
 * Sign-in through Ecosys authentication (OpenID Connect, Authorization Code with PKCE) when it is configured.
 * In development the API also offers /dev/token, so the app can be tried without it.
 */
export function SignIn() {
  const { signIn, signInWithEcosys, config } = useSession();
  const location = useLocation();
  const oidc = !!config?.oidcAuthority && !!config.oidcClientId;
  const [tenantId, setTenantId] = useState(
    () =>
      localStorage.getItem("ecosys.finance.devTenant") ?? crypto.randomUUID(),
  );
  const [userId, setUserId] = useState("accountant@example.com");
  const [token, setToken] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  async function devSignIn() {
    setBusy(true);
    setError(null);
    try {
      const result = await api.post<{ access_token: string }>("/dev/token", {
        tenantId,
        userId,
        permissions: ["finance.*"],
      });
      localStorage.setItem("ecosys.finance.devTenant", tenantId);
      signIn(result.access_token);
    } catch (e) {
      setError(e);
    } finally {
      setBusy(false);
    }
  }

  function tokenSignIn() {
    try {
      signIn(token.trim());
    } catch (e) {
      setError(e);
    }
  }

  return (
    <div className="mx-auto flex min-h-screen max-w-md flex-col justify-center gap-6 px-4">
      <div>
        <p className="text-sm font-semibold tracking-wide text-brand-700 uppercase">
          Ecosys Finance
        </p>
        <h1 className="mt-1 text-2xl font-semibold">Sign in</h1>
      </div>
      <ErrorMessage error={error} />
      {config === null && <p className="text-sm text-slate-500">Loading…</p>}
      {oidc && (
        <Button
          busy={busy}
          className="w-full"
          onClick={() => {
            setBusy(true);
            signInWithEcosys(location.pathname + location.search).catch(
              (e: unknown) => {
                setError(e);
                setBusy(false);
              },
            );
          }}
        >
          Sign in with Ecosys
        </Button>
      )}
      {config?.devSignIn && (
        <>
          <Card title="Development sign-in">
            <form
              className="space-y-3"
              onSubmit={(e) => {
                e.preventDefault();
                void devSignIn();
              }}
            >
              <Field
                label="Tenant"
                hint="Each tenant's books are isolated. Keep this to come back to the same data."
              >
                {(id) => (
                  <Input
                    id={id}
                    value={tenantId}
                    onChange={(e) => setTenantId(e.target.value)}
                    required
                  />
                )}
              </Field>
              <Field label="User">
                {(id) => (
                  <Input
                    id={id}
                    value={userId}
                    onChange={(e) => setUserId(e.target.value)}
                    required
                  />
                )}
              </Field>
              <Button type="submit" busy={busy} className="w-full">
                Sign in with all permissions
              </Button>
              <p className="text-xs text-slate-500">
                Works only when the API runs in the Development environment.
              </p>
            </form>
          </Card>
          <Card title="Ecosys access token">
            <form
              className="space-y-3"
              onSubmit={(e) => {
                e.preventDefault();
                tokenSignIn();
              }}
            >
              <Field label="Token">
                {(id) => (
                  <Input
                    id={id}
                    value={token}
                    onChange={(e) => setToken(e.target.value)}
                    placeholder="eyJ…"
                    required
                  />
                )}
              </Field>
              <Button type="submit" variant="secondary" className="w-full">
                Use token
              </Button>
            </form>
          </Card>
        </>
      )}
      {config && !oidc && !config.devSignIn && (
        <p className="text-sm text-slate-600">
          Sign-in is not configured. Set OIDC_AUTHORITY and OIDC_CLIENT_ID for
          this deployment.
        </p>
      )}
    </div>
  );
}
