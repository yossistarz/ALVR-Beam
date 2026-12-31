package com.avtl.beam;

import android.app.Activity;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.File;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.security.cert.CertificateException;
import java.util.Arrays;
import java.util.Locale;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLParameters;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;

// The menu never attaches an Android input view or writes an input pairing.
public final class PcMenu extends Thread {
    private static final String PROTOCOL = "alvr-beam-menu/1";
    private final String host, expected;
    private final int port;
    private final InputPairings pairings;
    private final Socket socket = new Socket();
    private final ConcurrentLinkedQueue<String> events = new ConcurrentLinkedQueue<>();
    private final ArrayBlockingQueue<Integer> commands = new ArrayBlockingQueue<>(1);
    private volatile boolean closed, confirmed;

    public PcMenu(Activity activity, String host, String expected) {
        this(activity.getNoBackupFilesDir(), host, 9946, expected);
    }

    public static boolean known(Activity activity, String id) {
        return !id.isEmpty() && new InputPairings(activity.getNoBackupFilesDir()).canResume(id);
    }

    public static String[] savedInputs(Activity activity) {
        return new InputPairings(activity.getNoBackupFilesDir()).savedIds();
    }

    public static boolean forgetInput(Activity activity, String id) throws IOException {
        if (!new InputPairings(activity.getNoBackupFilesDir()).forget(id)) return false;
        activity.getSharedPreferences("pc-input",0).edit().remove(id).apply();
        return true;
    }

    PcMenu(File folder, String host, int port, String expected) {
        super("AVTL-PC-menu");
        this.host = host;
        this.port = port;
        this.expected = expected;
        pairings = new InputPairings(folder);
        start();
    }

    public String poll() { return events.poll(); }
    public void confirm() { confirmed = true; }
    public void choose(int mode) {
        if (!closed && mode >= 1 && mode <= 3) commands.offer(mode);
    }
    public void close() {
        closed = true;
        interrupt();
        try { socket.close(); } catch (IOException ignored) { }
    }

    @Override public void run() {
        byte[] credential = null;
        boolean legacy = true;
        String error = "PC menu unavailable. Check or update the Streamer.";
        try {
            SSLContext tls = SSLContext.getInstance("TLS");
            tls.init(null, new TrustManager[]{new PcControls.PinnedHost(null)}, null);
            socket.connect(new InetSocketAddress(host, port), 5000);
            socket.setTcpNoDelay(true);
            try (SSLSocket channel = (SSLSocket)tls.getSocketFactory().createSocket(socket, host, port, true)) {
                channel.setSoTimeout(8000);
                SSLParameters parameters = channel.getSSLParameters();
                parameters.setApplicationProtocols(new String[]{PROTOCOL});
                channel.setSSLParameters(parameters);
                channel.startHandshake();
                if (!PROTOCOL.equals(channel.getApplicationProtocol())) return;
                legacy = false;
                byte[] cert = channel.getSession().getPeerCertificates()[0].getEncoded();
                MessageDigest sha = MessageDigest.getInstance("SHA-256");
                byte[] pin = sha.digest(cert);
                String id = InputPairings.serverId(pin);
                if (!expected.isEmpty() && !id.equals(expected)) throw new CertificateException();
                File saved = pairings.find(pin);
                // No saved credential crosses the wire unless the TLS certificate matches its pin.
                credential = saved == null ? new byte[32] : InputPairings.secret(saved, pin);
                if (saved == null) new SecureRandom().nextBytes(credential);
                DataOutputStream out = new DataOutputStream(channel.getOutputStream());
                DataInputStream in = new DataInputStream(channel.getInputStream());
                out.writeByte(saved == null ? 1 : 2);
                out.write(credential);
                out.flush();
                if (saved == null) {
                    sha.update(cert);
                    byte[] hash = sha.digest(credential);
                    StringBuilder code = new StringBuilder("#");
                    for (int i = 0; i < 6; i++) code.append(String.format(Locale.ROOT, "%02X", hash[i]));
                    events.offer(code.toString());
                    error = "PC menu approval cancelled or expired.";
                    channel.setSoTimeout(300);
                    long until = System.nanoTime() + TimeUnit.SECONDS.toNanos(90);
                    while (!confirmed && !closed) {
                        if (System.nanoTime() >= until) return;
                        try { in.read(); return; } // Declined or disconnected before Beam approval.
                        catch (SocketTimeoutException waiting) { }
                    }
                    if (closed) return;
                    out.writeByte(1);
                    out.flush();
                    channel.setSoTimeout(93000);
                }
                Arrays.fill(credential, (byte)0);
                error = saved == null ? "PC menu request declined." : "PC no longer recognizes this pairing.";
                int accepted = in.read();
                if (accepted != 1) {
                    if (accepted == 0 && saved != null && !closed) {
                        new android.util.AtomicFile(saved).delete();
                        error = "PC input pairing was revoked. Retry for one-time menu access.";
                    }
                    return;
                }
                events.offer("@" + id);
                error = "PC menu disconnected. Reconnect to this PC.";
                channel.setSoTimeout(20000);
                String previous = null;
                while (!closed) {
                    Integer command = previous == null ? Integer.valueOf(0) : commands.poll(3, TimeUnit.SECONDS);
                    out.writeByte(command == null ? 0 : command);
                    out.flush();
                    int length = in.readUnsignedShort();
                    if (length == 0 || length > 4096) return;
                    byte[] data = new byte[length];
                    in.readFully(data);
                    String status = new String(data, StandardCharsets.UTF_8);
                    if (!status.startsWith("{")) return;
                    if (command != null || !status.equals(previous)) events.offer(status);
                    previous = status;
                }
            }
        } catch (InterruptedException e) {
            interrupt();
        } catch (GeneralSecurityException | IOException e) {
            if (PcControls.ResumePolicy.identityFailure(e)) {
                legacy = false;
                error = "Cannot verify this PC's identity.";
            }
        } finally {
            if (credential != null) Arrays.fill(credential, (byte)0);
            try { socket.close(); } catch (IOException ignored) { }
            if (!closed) events.offer((legacy ? "?" : "!") + error);
        }
    }
}
