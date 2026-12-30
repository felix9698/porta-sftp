"""Run Check.exe against an isolated, password-authenticated local SFTP server."""
import asyncio, asyncssh, os, secrets, sys, tempfile
from pathlib import Path


async def main():
    target = Path(sys.argv[1]).resolve()
    parent = Path(sys.argv[2]).resolve()
    parent.mkdir(exist_ok=True, parents=True)
    base = Path(tempfile.mkdtemp(dir=parent))
    root = base / 'server'
    root.mkdir()
    pwd = secrets.token_hex(18)

    class Login(asyncssh.SSHServer):
        def begin_auth(self, username):
            return True

        def password_auth_supported(self):
            return True

        def validate_password(self, username, password):
            return username == 'tester' and password == pwd

    class Sftp(asyncssh.SFTPServer):
        def map_path(self, path):
            mapped = super().map_path(path)
            if not Path(os.fsdecode(mapped).removeprefix('/')).resolve().is_relative_to(root):
                raise asyncssh.SFTPPermissionDenied('outside test workspace')
            return mapped

    async with asyncssh.listen('127.0.0.1', 0, server_factory=Login,
                               server_host_keys=[asyncssh.generate_private_key('ssh-ed25519')],
                               sftp_factory=lambda c: Sftp(c, chroot=str(root)),
                               encoding=None) as server:
        child = await asyncio.create_subprocess_exec(
            str(target), str(base), str(server.get_port()), env=dict(os.environ, PORTA_TEST_PASSWORD=pwd))
        try:
            result = await asyncio.wait_for(child.wait(), 110)
        finally:
            if child.returncode is None:
                child.kill()
        return result


if __name__ == '__main__':
    sys.exit(asyncio.run(main()))
