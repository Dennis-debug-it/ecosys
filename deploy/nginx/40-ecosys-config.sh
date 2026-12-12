#!/bin/sh
# Writes the web app's runtime settings and the matching Content-Security-Policy when the container starts.
#   OIDC_AUTHORITY   Ecosys authentication issuer URL, for example https://auth.ecosys.example/realms/ecosys
#   OIDC_CLIENT_ID   The web app's public client id (Authorization Code with PKCE, no secret)
#   OIDC_SCOPE       Optional; default "openid profile offline_access"
#   DEV_SIGN_IN      "true" to show the Development sign-in (only works against a Development API)
set -eu

html=/usr/share/nginx/html
snippets=/etc/nginx/snippets
mkdir -p "$snippets"

json_string() {
    # Escapes backslashes and quotes for a JSON string value.
    printf '%s' "$1" | sed 's/\\/\\\\/g; s/"/\\"/g'
}

authority="${OIDC_AUTHORITY:-}"
client_id="${OIDC_CLIENT_ID:-}"
scope="${OIDC_SCOPE:-openid profile offline_access}"
dev="${DEV_SIGN_IN:-false}"
case "$dev" in true|false) ;; *) echo "DEV_SIGN_IN must be true or false" >&2; exit 1 ;; esac
case "$authority" in ""|https://*|http://localhost*|http://127.0.0.1*) ;; *) echo "OIDC_AUTHORITY must be an https URL" >&2; exit 1 ;; esac

cat > "$html/config.json" <<JSON
{"oidcAuthority":"$(json_string "$authority")","oidcClientId":"$(json_string "$client_id")","oidcScope":"$(json_string "$scope")","devSignIn":$dev}
JSON

# The browser calls the provider's discovery and token endpoints directly, so its origin must be allowed.
origin=""
if [ -n "$authority" ]; then
    origin=$(printf '%s' "$authority" | sed -E 's#^(https?://[^/]+).*#\1#')
fi
cat > "$snippets/security-headers.conf" <<CONF
add_header X-Content-Type-Options nosniff always;
add_header X-Frame-Options DENY always;
add_header Referrer-Policy same-origin always;
add_header Content-Security-Policy "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; connect-src 'self' $origin; frame-src 'self' $origin; form-action 'self' $origin; frame-ancestors 'none'" always;
CONF
