import { useEffect, useRef, useState } from "react";
import { useNavigate } from "react-router";
import { loadConfig, returnPath, userManager } from "../auth/oidc";
import { useSession } from "../auth/session";
import { Button, ErrorMessage } from "../components/ui";

/** Completes the OpenID Connect redirect: exchanges the code (with the PKCE verifier) for tokens, then goes back. */
export function AuthCallback() {
  const { signIn } = useSession();
  const navigate = useNavigate();
  const [error, setError] = useState<unknown>(null);
  const started = useRef(false);

  useEffect(() => {
    // The code can be redeemed once; StrictMode runs effects twice in development.
    if (started.current) return;
    started.current = true;
    void (async () => {
      try {
        const manager = userManager(await loadConfig());
        if (!manager) throw new Error("Ecosys sign-in is not configured.");
        const user = await manager.signinRedirectCallback();
        signIn(user.access_token);
        navigate(returnPath(user), { replace: true });
      } catch (e) {
        setError(e);
      }
    })();
  }, [navigate, signIn]);

  return (
    <div className="mx-auto flex min-h-screen max-w-md flex-col justify-center gap-4 px-4">
      {error ? (
        <>
          <ErrorMessage error={error} />
          <Button onClick={() => navigate("/", { replace: true })}>
            Back to sign-in
          </Button>
        </>
      ) : (
        <p className="text-sm text-slate-600">Signing you in…</p>
      )}
    </div>
  );
}
