namespace SkyrimTogetherLauncher.Services;

public static class VpsSetupGuide
{
    public static string BuildScript(string homeIp, int port) => $$"""
        #!/bin/bash
        set -e
        HOME_IP="{{homeIp}}"
        PORT="{{port}}"

        # Снять старые правила, если скрипт уже запускался (идемпотентность)
        iptables -t nat -D PREROUTING -p udp --dport $PORT -j DNAT --to-destination $HOME_IP:$PORT 2>/dev/null || true
        iptables -t nat -D POSTROUTING -p udp -d $HOME_IP --dport $PORT -j MASQUERADE 2>/dev/null || true
        iptables -D FORWARD -p udp -d $HOME_IP --dport $PORT -j ACCEPT 2>/dev/null || true
        iptables -D FORWARD -p udp -s $HOME_IP --sport $PORT -j ACCEPT 2>/dev/null || true

        # Всё, что приходит на VPS по udp/$PORT, перенаправляем на домашний сервер
        iptables -t nat -A PREROUTING -p udp --dport $PORT -j DNAT --to-destination $HOME_IP:$PORT
        iptables -t nat -A POSTROUTING -p udp -d $HOME_IP --dport $PORT -j MASQUERADE

        # FORWARD по умолчанию может быть DROP (ufw) — явно разрешаем только этот порт
        iptables -I FORWARD 1 -p udp -d $HOME_IP --dport $PORT -j ACCEPT
        iptables -I FORWARD 1 -p udp -s $HOME_IP --sport $PORT -j ACCEPT
        """;

    public const string Instructions = """
        1. Положи скрипт выше на VPS, например в /usr/local/sbin/relay.sh, и сделай исполняемым:
           chmod +x /usr/local/sbin/relay.sh

        2. Запусти один раз вручную, чтобы проверить:
           /usr/local/sbin/relay.sh

        3. Чтобы правила применялись заново при перезагрузке VPS, добавь systemd-сервис
           (/etc/systemd/system/sktogether-relay.service):

           [Unit]
           Description=Skyrim Together UDP relay
           After=network.target

           [Service]
           Type=oneshot
           ExecStart=/usr/local/sbin/relay.sh
           RemainAfterExit=yes

           [Install]
           WantedBy=multi-user.target

           Затем:
           systemctl daemon-reload
           systemctl enable --now sktogether-relay.service

        4. Друг подключается по адресу этого VPS и порту сервера — трафик дальше
           прозрачно летит на домашний сервер и обратно.
        """;
}
