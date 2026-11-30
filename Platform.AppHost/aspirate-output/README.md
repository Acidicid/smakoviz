# aspirate-output — Kubernetes-маніфести, згенеровані Aspir8 з AppHost (Лаб. 10, Частина 1)

> **Аналогія.** AppHost — це «меню на весь ресторан», а Aspir8 — перекладач, який переписує його мовою Kubernetes:
> кожен `AddProject`/`AddSqlServer`/`AddRabbitMQ` стає Deployment/StatefulSet + Service + ConfigMap.

Генерується в CI (`.github/workflows/k8s-lab10.yml`) командою:
```bash
cd Platform.AppHost
dotnet run -- --publisher manifest --output-path ./manifest.json
aspirate generate --non-interactive --skip-build --disable-secrets -m ./manifest.json \
  --image-pull-policy IfNotPresent --include-dashboard --output-path ./aspirate-output \
  --container-registry smakoviz --container-image-tag v1 -pa sql-password=... -pa jwt-signing-key=...
```

| Ресурс AppHost | Тут |
|---|---|
| сервіси `delivery-api`, `menu-api`, `reviews-api`, `auth-api`, `payments-api` | `<name>/deployment.yaml`, `service.yaml`, `kustomization.yaml` |
| `aggregator`, `api-gateway`, `identityserver` | те саме |
| інфраструктура `sql`, `mongo`, `redis`, `messaging`, `keycloak` | `statefulset.yaml` + `service.yaml` |
| Aspire Dashboard | `dashboard.yaml` |

**ConfigMap** (`configMapGenerator`) — несекретне: `services__<name>__http__0=http://<name>:8080` (Service Discovery),
`OTEL_*`, `HTTP_PORTS=8080`.
**Секретів у репозиторії немає**: усі паролі, рядки підключення та ключі винесено у `secretGenerator`
з env-файлом `.<name>.secrets`, який у `.gitignore`. Перелік потрібних ключів — `<name>/secrets.example.env`.

Розгорнути цей варіант локально (повний стек, важкий): згенеруйте власну копію з реальними секретами
(`aspirate generate -o ./aspirate-local` → `aspirate apply -i ./aspirate-local`) — вона теж у `.gitignore`.
Легкий ручний варіант для перевірки — у [`deploy/k8s/`](../../deploy/k8s/README.md).
