# NX 加载目录

install.ps1 只部署 startup/NxCad.dll。start-nx.ps1 只给它启动的 NX 进程传入 UGII_USER_DIR。使用 Siemens NX 1926 的 Startup 入口，卸载策略为 AtTermination。不需要改系统环境变量或 NX 的菜单文件。
