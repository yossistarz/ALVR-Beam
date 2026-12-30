package com.avtl.beam;

import java.io.DataInputStream;
import java.io.File;
import java.io.IOException;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.Arrays;

final class InputPairings {
    private static final String PREFIX = "avtl-input-";
    private final File folder;

    InputPairings(File folder) { this.folder = folder; }

    private File[] records() {
        File[] files = folder.listFiles((dir, name) -> name.startsWith(PREFIX) &&
            name.substring(PREFIX.length()).matches("[0-9a-f]{32}|[0-9]+(\\.[0-9]+){3}"));
        return files == null ? new File[0] : files;
    }

    static String serverId(byte[] pin) {
        byte[] hash;
        try { hash = MessageDigest.getInstance("SHA-256").digest(pin); }
        catch (NoSuchAlgorithmException e) { throw new AssertionError(e); }
        StringBuilder name = new StringBuilder(32);
        for (int i = 0; i < 16; i++) {
            byte b = hash[i];
            name.append(Character.forDigit((b & 255) >>> 4, 16));
            name.append(Character.forDigit(b & 15, 16));
        }
        return name.toString();
    }

    File target(byte[] pin) { return new File(folder, PREFIX + serverId(pin)); }

    boolean canResume(String id) {
        for (File file : records()) {
            if (id.isEmpty() || preference(file).equals(id)) return true;
            if (file.getName().contains(".")) {
                try { if (serverId(readPin(file)).equals(id)) return true; }
                catch (IOException ignored) { /* An unreadable legacy record cannot authorize resume. */ }
            }
        }
        return false;
    }

    static String preference(File record) { return record.getName().substring(PREFIX.length()); }

    // Legacy records use the old IP as their filename. Only the stored pin identifies the PC.
    File find(byte[] pin) throws IOException {
        File current = target(pin);
        if (current.exists()) return matches(current, pin) ? current : null;
        for (File file : records())
            if (file.getName().contains(".") && matches(file, pin)) return file;
        return null;
    }

    private static byte[] readPin(File file) throws IOException {
        try (DataInputStream in = new DataInputStream(Files.newInputStream(file.toPath()))) {
            byte[] stored = new byte[32];
            in.readFully(stored);
            return stored;
        }
    }

    private static boolean matches(File file, byte[] pin) throws IOException {
        return file.length() == 64 && MessageDigest.isEqual(readPin(file), pin);
    }

    static byte[] secret(File record, byte[] pin) throws IOException {
        byte[] saved = Files.readAllBytes(record.toPath());
        try {
            if (saved.length != 64 || !MessageDigest.isEqual(Arrays.copyOf(saved, 32), pin))
                throw new IOException("Invalid PC pairing");
            return Arrays.copyOfRange(saved, 32, 64);
        } finally { Arrays.fill(saved, (byte)0); }
    }
}
