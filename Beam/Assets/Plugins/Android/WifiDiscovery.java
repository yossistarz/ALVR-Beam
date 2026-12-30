package com.avtl.beam;

import android.app.Activity;
import android.net.ConnectivityManager;
import android.net.LinkAddress;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.util.Log;

import java.io.IOException;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.nio.ByteBuffer;
import java.nio.channels.DatagramChannel;
import java.nio.charset.StandardCharsets;
import java.util.LinkedHashSet;
import java.util.Set;

public final class WifiDiscovery implements AutoCloseable {
    private final DatagramChannel channel;
    private final Set<InetAddress> broadcasts = new LinkedHashSet<>();
    private final ByteBuffer buffer = ByteBuffer.allocate(128);
    private final int port;

    public static String vpnAddress(Activity activity) {
        ConnectivityManager manager = activity.getSystemService(ConnectivityManager.class);
        Network network = manager.getActiveNetwork();
        if (network == null) return "";
        NetworkCapabilities caps = manager.getNetworkCapabilities(network);
        if (caps == null || !caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) return "";
        LinkProperties properties = manager.getLinkProperties(network);
        if (properties != null) for (LinkAddress link : properties.getLinkAddresses()) {
            InetAddress address = link.getAddress();
            if (address instanceof Inet4Address &&
                    (ByteBuffer.wrap(address.getAddress()).getInt() & 0xffc00000) == 0x64400000)
                return address.getHostAddress();
        }
        return "";
    }

    static InetAddress broadcast(InetAddress address, int prefix) throws IOException {
        if (!(address instanceof Inet4Address) || prefix <= 0 || prefix > 30 ||
            address.isLoopbackAddress() || address.isAnyLocalAddress()) return null;
        int ip = ByteBuffer.wrap(address.getAddress()).getInt();
        if ((ip & 0xffc00000) == 0x64400000) return null;
        return InetAddress.getByAddress(ByteBuffer.allocate(4).putInt(ip | (-1 >>> prefix)).array());
    }

    interface NetworkBinding {
        void bind(DatagramSocket socket) throws IOException;
    }

    static boolean bindWifi(DatagramSocket socket, InetAddress local, NetworkBinding network) throws IOException {
        socket.bind(new InetSocketAddress(local, 0));
        try {
            network.bind(socket);
            return true;
        } catch (IOException | SecurityException denied) {
            // Some VPNs disallow explicit network selection. Keep Android's normal routing.
            return false;
        }
    }

    public WifiDiscovery(Activity activity, int port) throws IOException {
        this.port = port;
        ConnectivityManager manager = activity.getSystemService(ConnectivityManager.class);
        channel = DatagramChannel.open();
        try {
            channel.configureBlocking(false);
            channel.socket().setBroadcast(true);
            // Bind this socket only. The VPN must remain available for selected hosts.
            for (Network network : manager.getAllNetworks()) {
                NetworkCapabilities caps = manager.getNetworkCapabilities(network);
                if (caps == null || !caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                        || !caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)) continue;
                LinkProperties properties = manager.getLinkProperties(network);
                if (properties == null) continue;
                InetAddress local = null;
                for (LinkAddress link : properties.getLinkAddresses()) {
                    InetAddress target = broadcast(link.getAddress(), link.getPrefixLength());
                    if (target == null) continue;
                    local = link.getAddress();
                    broadcasts.add(target);
                    break;
                }
                if (local == null) continue;
                if (bindWifi(channel.socket(), local, network::bindSocket))
                    broadcasts.add(InetAddress.getByName("255.255.255.255"));
                else
                    Log.i("AVTL", "Wi-Fi network selection unavailable; using local subnet discovery.");
                return;
            }
            channel.socket().bind(new InetSocketAddress(0));
            Network active = manager.getActiveNetwork();
            NetworkCapabilities caps = active == null ? null : manager.getNetworkCapabilities(active);
            if (caps != null && caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                    && caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET))
                broadcasts.add(InetAddress.getByName("255.255.255.255"));
        } catch (IOException | RuntimeException e) {
            channel.close();
            throw e;
        }
    }

    public void send(String query) {
        byte[] bytes = query.getBytes(StandardCharsets.US_ASCII);
        for (InetAddress address : broadcasts) {
            try { channel.send(ByteBuffer.wrap(bytes), new InetSocketAddress(address, port)); }
            catch (IOException ignored) { /* Another broadcast route may still work. */ }
        }
    }

    public String poll() throws IOException {
        buffer.clear();
        InetSocketAddress sender = (InetSocketAddress)channel.receive(buffer);
        if (sender == null) return null;
        if (sender.getPort() != port || !(sender.getAddress() instanceof Inet4Address)) return "";
        return sender.getAddress().getHostAddress() + " " +
            new String(buffer.array(), 0, buffer.position(), StandardCharsets.UTF_8);
    }

    @Override public void close() throws IOException { channel.close(); }
}
