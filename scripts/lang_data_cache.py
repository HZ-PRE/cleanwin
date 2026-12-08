"""Cache expansion metadata; rule text follows the existing Chinese/English fallback chain."""
BROWSERS = [('edge', 'Microsoft Edge'), ('chrome', 'Google Chrome'), ('brave', 'Brave'), ('opera', 'Opera'),
            ('opera_roaming', 'Opera (Roaming)'), ('opera_gx', 'Opera GX'), ('vivaldi', 'Vivaldi'), ('chromium', 'Chromium')]
RULES = []
for key, name in BROWSERS:
    if key in ('opera_roaming', 'opera_gx', 'vivaldi', 'chromium'):
        RULES.append((key + '_cache', name + ' 缓存', '浏览器用于加速页面加载的可重建缓存',
                      '关闭浏览器后清理；保留登录信息、密码与离线网页缓存', name + ' cache',
                      'Rebuildable browser page caches', 'Close the browser first. Logins, passwords and offline web caches are retained.'))
    RULES.append((key + '_offline_cache', name + ' 离线网页缓存', '网站及网页应用保存的离线资源',
                  '清理后离线页面可能无法使用，需要联网重新加载；默认不勾选', name + ' offline web cache',
                  'Resources saved by websites and web apps for offline use',
                  'Offline pages may stop working until downloaded again. Not selected by default.'))

for key, zh, en in [('dingtalk_cache', '钉钉网页缓存', 'DingTalk web cache'), ('lark_cache', '飞书网页缓存', 'Lark web cache'),
                    ('cursor_cache', 'Cursor 缓存', 'Cursor cache'), ('windsurf_cache', 'Windsurf 缓存', 'Windsurf cache'),
                    ('vscodium_cache', 'VSCodium 缓存', 'VSCodium cache')]:
    RULES.append((key, zh, '客户端内嵌网页的临时缓存', '关闭软件后清理；保留账号数据、文档、聊天记录与备份',
                  en, 'Temporary caches of embedded web views', 'Close the app first. Account data, documents, chat history and backups are retained.'))
for key, zh, en in [('wecom_logs', '企业微信旧日志', 'WeCom old logs'), ('meeting_logs', '腾讯会议 / Zoom 旧日志', 'Tencent Meeting / Zoom old logs')]:
    RULES.append((key, zh, '七天以上的诊断日志', '旧排障日志将删除；不扫描聊天文件或会议录制',
                  en, 'Diagnostic logs older than seven days', 'Old diagnostic logs are removed. Chat files and meeting recordings are not scanned.'))
RULES += [
 ('music_web_cache', '网易云音乐 / QQ 音乐网页缓存', '音乐客户端内嵌网页缓存', '关闭软件后清理；保留下载歌曲、离线音乐和用户资料',
  'NetEase CloudMusic / QQ Music web cache', 'Embedded web view caches', 'Close the app first. Downloaded songs, offline music and user data are retained.'),
 ('vlc_art_cache', 'VLC 封面缓存', '播放器下载或生成的专辑封面', '封面可能需要重新获取；保留视频、音乐和播放列表',
  'VLC artwork cache', 'Album artwork generated or downloaded by the player', 'Artwork may need to be fetched again. Media files and playlists are retained.'),
 ('spotify_media_cache', 'Spotify 媒体缓存', 'Spotify 本地媒体存储', '可能失去离线播放能力并需要重新下载，确认不再需要后清理',
  'Spotify media cache', 'Local media storage used by Spotify', 'Offline playback may be lost and downloads may be needed again. Clear only when no longer needed.'),
 ('launcher_web_cache', '游戏启动器网页缓存', 'Battle.net / EA 启动器内嵌网页缓存', '关闭启动器后清理；不扫描游戏安装目录、下载与存档',
  'Game launcher web caches', 'Embedded web caches used by Battle.net / EA launchers', 'Close launchers first. Game installations, downloads and saves are not scanned.'),
 ('component_cleanup', 'Windows 旧组件维护', '由 Windows 官方工具清理已被替代的系统组件，空间由系统决定',
  '需管理员授权，可能耗时数分钟或要求重启；开始后请等待完成，无法通过隔离区撤销',
  'Windows component maintenance', 'Windows servicing removes superseded components; space is determined by Windows',
  'Requires administrator permission. May take several minutes or require a restart. Wait for completion; quarantine cannot undo it.'),
]

# Ordered zh-CN, zh-TW, en-US, ja-JP, ko-KR, fr-FR, es-ES, de-DE.
ROWS = {
 'clean.scan.limit': ['缓存目录数量过多，请缩小扫描范围。', '快取目錄過多，請縮小掃描範圍。', 'Too many cache directories. Narrow the scan scope.', 'キャッシュフォルダーが多すぎます。範囲を狭めてください。', '캐시 폴더가 너무 많습니다. 검사 범위를 줄이세요.', 'Trop de dossiers de cache. Réduisez la portée.', 'Demasiadas carpetas de caché. Reduce el alcance.', 'Zu viele Cacheordner. Scanbereich eingrenzen.'],
 'clean.app.running': ['相关软件仍在运行，请完全退出后重新扫描清理。', '相關軟體仍在執行，請完全結束後重新掃描。', 'The app is still running. Exit it completely, then scan again.', 'アプリが実行中です。完全に終了して再スキャンしてください。', '앱이 실행 중입니다. 완전히 종료하고 다시 검사하세요.', 'L’application est active. Fermez-la complètement puis relancez l’analyse.', 'La aplicación sigue abierta. Ciérrala completamente y vuelve a analizar.', 'Anwendung läuft noch. Vollständig beenden und erneut scannen.'],
 'clean.cache.changed': ['文件在扫描后发生变化，已跳过，请重新扫描。', '檔案在掃描後變更，已略過，請重新掃描。', 'The file changed after scanning and was skipped. Scan again.', 'スキャン後に変更されたためスキップしました。再スキャンしてください。', '검사 후 파일이 변경되어 건너뛰었습니다. 다시 검사하세요.', 'Fichier modifié après analyse, ignoré. Relancez l’analyse.', 'El archivo cambió tras el análisis y se omitió. Analiza de nuevo.', 'Datei seit dem Scan geändert und übersprungen. Erneut scannen.'],
 'clean.update.busy': ['更新服务正在运行、系统等待重启或无法确认更新状态，已跳过。请完成更新并重启后再试；不会强制停止更新服务。', '更新服務執行中、等待重新啟動或無法確認狀態，已略過。請完成更新並重啟後再試；不會強制停止更新服務。', 'Update services are active, a restart is pending or update status is unknown. Skipped. Complete updates and restart before retrying; update services are not forcibly stopped.', '更新サービス実行中、再起動待ち、または状態不明のためスキップしました。更新後に再起動してください。サービスは強制停止しません。', '업데이트 서비스 실행 중, 재시작 대기 또는 상태 확인 불가로 건너뛰었습니다. 업데이트 및 재시작 후 시도하세요. 서비스를 강제 중지하지 않습니다.', 'Services de mise à jour actifs, redémarrage requis ou état inconnu : ignoré. Terminez les mises à jour et redémarrez. Aucun service arrêté de force.', 'Servicios de actualización activos, reinicio pendiente o estado desconocido: omitido. Completa las actualizaciones y reinicia. No se fuerzan detenciones.', 'Updatedienste aktiv, Neustart ausstehend oder Status unbekannt: übersprungen. Updates abschließen und neu starten. Kein erzwungener Dienststopp.'],
 'clean.component.note': ['系统维护操作，不预估或虚报释放空间。', '系統維護操作，不預估或虛報釋放空間。', 'System maintenance; freed space is not estimated or claimed.', 'システム保守です。解放容量は推定しません。', '시스템 유지 관리 작업입니다. 확보 공간을 추정하지 않습니다.', 'Maintenance système ; aucun gain d’espace estimé.', 'Mantenimiento del sistema; no se estima espacio liberado.', 'Systemwartung; freigegebener Speicher wird nicht geschätzt.'],
 'clean.component.failed': ['系统维护未完成。可能取消了管理员授权、Windows 正在更新或需要重启；请完成更新后重试。', '系統維護未完成。可能取消管理員授權、Windows 更新中或需重啟；請完成更新後重試。', 'Maintenance did not complete. Administrator approval may have been cancelled, Windows may be updating or need a restart. Complete updates and retry.', '保守が完了しませんでした。管理者承認の取消、更新中、再起動待ちが考えられます。更新完了後に再試行してください。', '유지 관리 미완료. 관리자 승인 취소, 업데이트 중 또는 재시작 필요일 수 있습니다. 업데이트 완료 후 시도하세요.', 'Maintenance incomplète : autorisation annulée, mise à jour ou redémarrage requis. Terminez les mises à jour et réessayez.', 'Mantenimiento incompleto: autorización cancelada, actualización o reinicio pendiente. Completa las actualizaciones y reintenta.', 'Wartung nicht abgeschlossen: Freigabe abgebrochen, Update läuft oder Neustart erforderlich. Updates abschließen und erneut versuchen.'],
}
