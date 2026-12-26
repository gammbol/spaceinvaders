import ctypes
import ctypes.util
import json
import os
import socket
import ssl
import subprocess
import sys
import tempfile

sodium = ctypes.CDLL(ctypes.util.find_library('sodium'))
sodium.sodium_init()
sodium.crypto_secretbox_easy.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_ulonglong, ctypes.c_void_p, ctypes.c_void_p]
sodium.crypto_secretbox_open_easy.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_ulonglong, ctypes.c_void_p, ctypes.c_void_p]

def seal(identity, key, text):
    nonce = os.urandom(24)
    output = ctypes.create_string_buffer(len(text) + 16)
    assert sodium.crypto_secretbox_easy(output, text, len(text), nonce, key) == 0
    return identity + nonce + output.raw

def open_packet(packet, identity, key):
    assert packet[:8] == identity and len(packet) >= 48
    nonce, cipher = packet[8:32], packet[32:]
    output = ctypes.create_string_buffer(len(cipher) - 16)
    assert sodium.crypto_secretbox_open_easy(output, cipher, len(cipher), nonce, key) == 0
    return json.loads(output.raw)

class Client:
    def __init__(self, port, cert):
        raw = socket.create_connection(('127.0.0.1', port), timeout=10)
        context = ssl.create_default_context(cafile=cert)
        self.sock = context.wrap_socket(raw, server_hostname='localhost')
        self.sock.settimeout(10)
        self.file = self.sock.makefile('rb')
        self.inbox = []
        assert self.expect('hello')['version'] == 2
    def send(self, **msg):
        self.sock.sendall((json.dumps(msg, ensure_ascii=False)+'\n').encode())
    def expect(self, kind):
        for i, value in enumerate(self.inbox):
            if value['type'] == kind:
                return self.inbox.pop(i)
        while True:
            line = self.file.readline()
            assert line, 'connection closed while waiting for ' + kind
            value = json.loads(line)
            if value['type'] == kind:
                return value
            if value['type'] != 'state':
                if value['type'] == 'error': raise AssertionError(value)
                self.inbox.append(value)
    def account(self, name):
        self.send(type='register', name=name, password='test-password-123')
        assert self.expect('registered')['name'] == name
        self.login(name)
    def login(self, name):
        self.send(type='login', name=name, password='test-password-123')
        assert self.expect('logged_in')['name'] == name
    def close(self):
        self.file.close()
        self.sock.close()

def launch(executable, tmp, port):
    db = os.path.join(tmp, 'accounts.db')
    key = os.path.join(tmp, 'database.key')
    cert = os.path.join(tmp, 'cert.pem')
    tlskey = os.path.join(tmp, 'tls.key')
    proc = subprocess.Popen([executable, str(port), db, key, cert, tlskey],
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
    assert 'Listening' in proc.stdout.readline(), 'server failed to start'
    return proc

def stop(proc):
    proc.terminate()
    proc.wait(timeout=10)
    assert proc.returncode == 0

def free_port():
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        return sock.getsockname()[1]

def main():
    with tempfile.TemporaryDirectory() as tmp:
        cert = os.path.join(tmp, 'cert.pem')
        tlskey = os.path.join(tmp, 'tls.key')
        subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1',
                        '-keyout', tlskey, '-out', cert, '-subj', '/CN=localhost',
                        '-addext', 'subjectAltName=DNS:localhost'], check=True,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        port = free_port()
        proc = launch(sys.argv[1], tmp, port)
        try:
            # An untrusted self-signed certificate must fail verification.
            with socket.create_connection(('127.0.0.1', port), timeout=10) as raw:
                try:
                    ssl.create_default_context().wrap_socket(raw, server_hostname='localhost')
                    raise AssertionError('untrusted certificate accepted')
                except ssl.SSLCertVerificationError:
                    pass
            a, b, spectator, bot = [Client(port, cert) for _ in range(4)]
            for client, name in [(a, 'Alice'), (b, 'Bob'), (spectator, 'Carol'), (bot, 'Dave')]:
                client.account(name)
            a.send(type='create_room'); room = a.expect('room_created')['room_id']
            b.send(type='list_rooms'); assert room in [entry['id'] for entry in b.expect('rooms')['rooms']]
            b.send(type='join_room', room_id=room)
            assert a.expect('match_start')['you'] == 0
            assert b.expect('match_start')['you'] == 1
            spectator.send(type='list_matches'); assert room in [entry['id'] for entry in spectator.expect('matches')['matches']]
            spectator.send(type='spectate', room_id=room)
            assert spectator.expect('spectate_start')['room_id'] == room
            spectator.send(type='input', move=1, fire=False)
            assert spectator.expect('error')['code'] == 'invalid_state'
            a.send(type='chat', message='Привет!')
            for client in (a, b, spectator):
                assert client.expect('chat')['message'] == 'Привет!'
            b.send(type='udp_offer'); offer = b.expect('udp_offer')
            identity, key = bytes.fromhex(offer['id']), bytes.fromhex(offer['key'])
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as u:
                u.settimeout(10)
                tampered = bytearray(seal(identity, key, b'bind')); tampered[-1] ^= 1
                u.sendto(tampered, ('127.0.0.1', offer['port']))
                u.sendto(seal(identity, key, b'bind'), ('127.0.0.1', offer['port']))
                assert b.expect('udp_ready')['id'] == offer['id']
                packet, _ = u.recvfrom(1200)
                state = open_packet(packet, identity, key)
                assert state['type'] == 'state' and state['room_id'] == room
            b.send(type='udp_disable'); b.expect('udp_disabled')
            bot.send(type='play_bot'); assert bot.expect('match_start')['bot'] is True
            bot.send(type='leave_room'); assert bot.expect('match_end')['winner'] == 1
            bot.expect('left_room')
            b.send(type='leave_room')
            assert b.expect('match_end')['winner'] == 0
            b.expect('left_room')
            assert a.expect('match_end')['reason'] == 'forfeit'
            assert spectator.expect('match_end')['room_id'] == room
            assert 'first_win' in a.expect('achievements')['unlocked']
            a.send(type='scores'); assert a.expect('scores')['scores'][0] == {'name':'Alice', 'wins':1}
            a.send(type='create_room'); second = a.expect('room_created')['room_id']
            b.send(type='join_room', room_id=second); a.expect('match_start'); b.expect('match_start')
            b.close()
            assert a.expect('match_end')['reason'] == 'disconnect'
            a.send(type='scores'); assert a.expect('scores')['scores'][0] == {'name':'Alice', 'wins':2}
            for client in (a,spectator,bot): client.close()
        finally: stop(proc)
        port = free_port()
        proc = launch(sys.argv[1], tmp, port)
        try:
            a = Client(port, cert); a.login('Alice')
            a.send(type='get_achievements'); assert 'first_win' in a.expect('achievements')['unlocked']
            a.send(type='scores'); assert a.expect('scores')['scores'][0] == {'name':'Alice', 'wins':2}
            a.close()
        finally: stop(proc)

if __name__ == '__main__': main()
