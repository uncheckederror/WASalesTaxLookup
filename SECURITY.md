# Security

Report security issues privately to the repository maintainers. Do not publish credentials or state-API secrets.

Deployment secrets belong in environment variables or service environment files, never in source control.
The Docker image runs as a non-root numeric user and systemd uses a dedicated `salestax` account.
