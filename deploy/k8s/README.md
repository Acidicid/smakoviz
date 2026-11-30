# SmakoViz · ручний деплой у Kubernetes (Лаб. 10, Частина 2)

> **Аналогія.** Kubernetes — це шеф-кухар, якому дають не інструкцію «що робити», а **опис бажаного стану**:
> «хочу 2 кухарі на гарячому цеху, 1 на холодному». Він сам стежить, щоб так було: хтось зліг — ставить заміну.
> `Deployment` = скільки кухарів і за яким рецептом (образом), `Service` = номер телефону цеху,
> `ConfigMap` = дошка з загальними оголошеннями, `Secret` = сейф із ключами (паролі, рядки підключення).

## Що тут лежить

| Файл | Що описує |
|---|---|
| `menu-api-deployment.yaml` / `menu-api-service.yaml` | Menu API (у методичці — **catalog-api**; домен SmakoViz: Catalog → Menu) |
| `auth-api-deployment.yaml` / `auth-api-service.yaml` | Auth Service (Лаб. 09) — видає JWT, без нього Gateway не пустить до `/api/menu` |
| `api-gateway-deployment.yaml` / `api-gateway-service.yaml` | YARP Gateway — єдина точка входу |
| `configmap.yaml` | `services__<name>__http__0` для Service Discovery + несекретні налаштування |
| `infra/sql.yaml`, `infra/messaging.yaml` | SQL Server і RabbitMQ (по 1 репліці — stateful) |
| `kustomization.yaml` | `kubectl apply -k deploy/k8s` — усе одним махом |

Кожен Deployment сервісу: `replicas: 2`, `imagePullPolicy: IfNotPresent`, `containerPort: 8080`,
`livenessProbe` → `/health/live`, `readinessProbe` → `/health/ready`, `envFrom` → `configMapRef` + `secretRef`.
Кожен Service: `type: ClusterIP`, `selector: app: <name>`, `port: 80 → targetPort: 8080`.

### Service Discovery: як Gateway знаходить Menu API
У `Platform.ApiGateway/appsettings.json` адреса кластера — `http://menu-api`. У розробці Aspire підставляє реальний порт
через змінну `services__menu-api__http__0`. У Kubernetes ту саму змінну дає **ConfigMap**:
`services__menu-api__http__0: "http://menu-api"` → це DNS-ім'я **ClusterIP Service** `menu-api` (порт 80 → под 8080).
Код Gateway не змінюється взагалі — змінюється лише «телефонна книга».

## 0. Підготовка (один раз)

1. Docker Desktop → **Settings → Kubernetes → Enable Kubernetes** → *Apply & restart* (чекати зелений значок).
2. Перевірити контекст:
   ```powershell
   kubectl config use-context docker-desktop
   kubectl get nodes          # STATUS = Ready
   ```

## 1. Зібрати образи (з КОРЕНЯ репозиторію)

Dockerfile-и багатоетапні: `sdk:9.0` (збірка) → `aspnet:9.0` (лише рантайм, порт 8080).

```powershell
docker build -t smakoviz/menu-api:v1    -f Services/Menu/Menu.Api/Dockerfile .
docker build -t smakoviz/auth-api:v1    -f Services/Auth/Auth.Api/Dockerfile .
docker build -t smakoviz/api-gateway:v1 -f Platform.ApiGateway/Dockerfile .
docker images smakoviz/*
```
Docker Desktop Kubernetes бачить локальні образи, тому `imagePullPolicy: IfNotPresent` бере їх без реєстру.

## 2. Створити Secrets (НЕ в репозиторії!)

Секрети створюються командою `kubectl create secret` — у git вони не потрапляють.
Значення нижче — **приклад для локального кластера**; для реального середовища згенеруйте власні.

```powershell
$SA   = "SmakoViz_K8s_2026!"
$JWT  = "smakoviz-k8s-jwt-signing-key-2026-change-me-in-production-64chars!!"
$RMQ  = "smakoviz-rmq-2026"

kubectl create secret generic sql-secrets `
  --from-literal=MSSQL_SA_PASSWORD=$SA

kubectl create secret generic messaging-secrets `
  --from-literal=RABBITMQ_DEFAULT_USER=smakoviz `
  --from-literal=RABBITMQ_DEFAULT_PASS=$RMQ

kubectl create secret generic menu-api-secrets `
  --from-literal="ConnectionStrings__MenuDb=Server=sql,1433;Database=SmakoViz_Menu;User Id=sa;Password=$SA;TrustServerCertificate=True" `
  --from-literal="ConnectionStrings__messaging=amqp://smakoviz:$RMQ@messaging:5672" `
  --from-literal="Jwt__SigningKey=$JWT"

kubectl create secret generic auth-api-secrets `
  --from-literal="ConnectionStrings__IdentityDb=Server=sql,1433;Database=SmakoViz_Identity;User Id=sa;Password=$SA;TrustServerCertificate=True" `
  --from-literal="Jwt__SigningKey=$JWT" `
  --from-literal="Seed__AdminPassword=Admin#2026" `
  --from-literal="Seed__UserPassword=Olena#2026"

kubectl create secret generic api-gateway-secrets `
  --from-literal="Jwt__SigningKey=$JWT"

kubectl get secrets
```
Один і той самий `Jwt__SigningKey` у Auth Service (підписує токен) і в Gateway/Menu API (перевіряють підпис).

## 3. Застосувати маніфести

```powershell
kubectl apply -k deploy/k8s
# або по файлах:
# kubectl apply -f deploy/k8s/infra/ ; kubectl apply -f deploy/k8s/

kubectl get pods -w          # чекати, поки всі 2/2 menu-api, auth-api, api-gateway стануть READY 1/1 (Ctrl+C)
kubectl get deploy,svc,configmap
```
Перший старт SQL Server займає ~30–60 с, тому поди сервісів кілька разів можуть бути `0/1 Running`
(readiness ще чекає базу) — це нормально, Kubernetes просто не шле їм трафік, доки вони не готові.

## 4. Перевірка

```powershell
kubectl port-forward service/api-gateway 8080:80
```
В іншому вікні PowerShell:
```powershell
# health (без токена)
Invoke-RestMethod http://localhost:8080/health/live
Invoke-RestMethod http://localhost:8080/health/ready

# логін через Gateway → Auth Service → токен
$body  = @{ login = "admin@smakoviz.local"; password = "Admin#2026" } | ConvertTo-Json
$token = (Invoke-RestMethod http://localhost:8080/api/auth/login -Method Post -Body $body -ContentType "application/json").accessToken

# Gateway → (ConfigMap: services__menu-api__http__0) → Service menu-api → один із 2 подів
Invoke-RestMethod http://localhost:8080/api/menu/dishes -Headers @{ Authorization = "Bearer $token" }
```

Логи й стан:
```powershell
kubectl logs deploy/menu-api --tail=30
kubectl describe deploy menu-api        # Replicas: 2 desired | 2 available, Liveness/Readiness probes
kubectl get endpoints menu-api          # дві IP-адреси подів за одним Service
```

## 5. Прибирання

```powershell
kubectl delete -k deploy/k8s
kubectl delete secret sql-secrets messaging-secrets menu-api-secrets auth-api-secrets api-gateway-secrets
```
