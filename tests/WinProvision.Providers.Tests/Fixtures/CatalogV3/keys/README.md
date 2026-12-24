# Test-Only ECDSA P-256 Keypair

The keys in this directory (`test-only-private.pem` and `test-only-public.pem`) are **strictly for automated unit and integration tests**.

- **Algorithm:** ECDSA P-256 (NIST P-256 / `prime256v1`)
- **Private key format:** PKCS#8 PEM (`BEGIN PRIVATE KEY`)
- **Public key format:** SPKI PEM (`BEGIN PUBLIC KEY`)
- **Production use:** **NEVER** use these keys for production artifacts. Production signing keys are injected exclusively via the `SIGNING_KEY` environment variable.
