import type { User } from "oidc-client-ts";
import { afterEach, describe, expect, it, vi } from "vitest";

const user = (state: unknown) => ({ state }) as unknown as User;

describe("returnPath", () => {
  it("returns to the page the user asked for", async () => {
    const { returnPath } = await import("./oidc");
    expect(
      returnPath(user({ returnTo: "/c/123/journals?status=Submitted" })),
    ).toBe("/c/123/journals?status=Submitted");
  });

  it("refuses to send the user to another site", async () => {
    const { returnPath } = await import("./oidc");
    expect(returnPath(user({ returnTo: "https://evil.example/" }))).toBe("/");
    expect(returnPath(user({ returnTo: "//evil.example/" }))).toBe("/");
    expect(returnPath(user(undefined))).toBe("/");
    expect(returnPath(null)).toBe("/");
  });
});

describe("loadConfig", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.resetModules();
  });

  it("reads the deployment's settings", async () => {
    vi.stubGlobal(
      "fetch",
      vi.fn(
        async () =>
          new Response(
            JSON.stringify({
              oidcAuthority: "https://auth.example",
              oidcClientId: "web",
              devSignIn: false,
            }),
          ),
      ),
    );
    const { loadConfig, userManager } = await import("./oidc");
    const config = await loadConfig();
    expect(config).toMatchObject({
      oidcAuthority: "https://auth.example",
      oidcClientId: "web",
      devSignIn: false,
    });
    expect(userManager(config)?.settings.response_type).toBe("code");
  });

  it("falls back to development sign-in when there is no config file", async () => {
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => new Response("", { status: 404 })),
    );
    const { loadConfig, userManager } = await import("./oidc");
    const config = await loadConfig();
    expect(config.oidcAuthority).toBeUndefined();
    expect(config.devSignIn).toBe(true);
    expect(userManager(config)).toBeNull();
  });
});
