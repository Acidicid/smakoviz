"""Лаб. 10: прибирає секрети з виводу Aspir8 перед комітом.

Aspir8 кладе env контейнерів (паролі RabbitMQ/SQL/Mongo/Redis) і параметри AppHost (Jwt__SigningKey, ClientSecret)
у configMapGenerator.literals — тобто відкритим текстом. Скрипт переносить усі чутливі ключі у secretGenerator
з env-файлом `.<resource>.secrets` (він у .gitignore), додає secretRef у Deployment/StatefulSet
і пише шаблон `secrets.example.env` (лише ключі, без значень).
"""
import pathlib, re, sys
import yaml

SENSITIVE = re.compile(r"(PASS|PASSWORD|SECRET|SigningKey|^ConnectionStrings__|_KEY$|ADMIN_PASSWORD)", re.I)
root = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "Platform.AppHost/aspirate-output")
dummy = "--dummy" in sys.argv   # створити .secrets з CHANGE_ME для перевірки `kubectl kustomize`

for kfile in sorted(root.glob("*/kustomization.yaml")):
    res = kfile.parent.name
    k = yaml.safe_load(kfile.read_text())
    moved = []
    for cm in k.get("configMapGenerator", []) or []:
        keep = []
        for lit in cm.get("literals", []) or []:
            key = lit.split("=", 1)[0]
            if SENSITIVE.search(key):
                moved.append(key)      # значення НЕ зберігається
            else:
                keep.append(lit)
        cm["literals"] = keep
    secret_name = f"{res}-secrets"
    env_file = f".{res}.secrets"
    if moved or any(g.get("name") == secret_name for g in k.get("secretGenerator", []) or []):
        gens = k.setdefault("secretGenerator", [])
        if not any(g.get("name") == secret_name for g in gens):
            gens.append({"name": secret_name, "envs": [env_file]})
        # шаблон ключів (значення задає розробник локально або kubectl create secret)
        example = kfile.parent / "secrets.example.env"
        old = [l.split("=", 1)[0] for l in example.read_text().splitlines()] if example.exists() else []
        keys = sorted(set(old) | set(moved))
        example.write_text("# скопіюйте у ." + res + ".secrets і заповніть (файл .secrets у .gitignore)\n"
                           + "".join(f"{x}=\n" for x in keys if x and not x.startswith("#")))
        if dummy:
            (kfile.parent / env_file).write_text("".join(f"{x}=CHANGE_ME\n" for x in keys if x and not x.startswith("#")) or "PLACEHOLDER=CHANGE_ME\n")
        # secretRef у workload
        for wf in (kfile.parent / "deployment.yaml", kfile.parent / "statefulset.yaml"):
            if not wf.exists():
                continue
            w = yaml.safe_load(wf.read_text())
            for c in w["spec"]["template"]["spec"]["containers"]:
                ef = c.setdefault("envFrom", [])
                if not any(e.get("secretRef", {}).get("name") == secret_name for e in ef):
                    ef.append({"secretRef": {"name": secret_name}})
            wf.write_text("---\n" + yaml.safe_dump(w, sort_keys=False, allow_unicode=True))
    kfile.write_text(yaml.safe_dump(k, sort_keys=False, allow_unicode=True))
    print(f"{res}: moved to Secret -> {moved}")
