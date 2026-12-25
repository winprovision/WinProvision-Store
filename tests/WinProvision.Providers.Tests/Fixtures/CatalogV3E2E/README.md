# CatalogV3E2E Fixture

Fixture estática de catálogo assinado no formato v3 usada pelos testes automatizados de integração de `WinProvision.Providers.Tests`.

Os manifestos e índices desta pasta são assinados com o par de chaves **ECDSA P-256** exclusivo de teste (`test-only-private.pem` e `test-only-public.pem`), utilizado exclusivamente para validar verificação de assinatura, parsing de metadados e seleção de pacotes em ambiente isolado de testes.

> **Aviso:** essas chaves não têm uso em produção e não devem ser reutilizadas fora desta suíte de testes.
