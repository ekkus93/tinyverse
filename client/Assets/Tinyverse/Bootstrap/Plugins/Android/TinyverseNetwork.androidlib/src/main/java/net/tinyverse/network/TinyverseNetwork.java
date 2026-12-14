package net.tinyverse.network;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import java.util.ArrayList;
import java.util.List;

/**
 * Keeps the app's sockets on Wi-Fi or Ethernet (SPEC_ANDROID_WIFI 3). Called from C# (Bootstrap/AndroidNetwork.cs),
 * from any thread; every method is synchronized and returns at once. C# polls {@link #hasLocalNetwork()} instead of
 * receiving callbacks, so no Java thread ever calls into Unity.
 *
 * "Local" means a network with Wi-Fi or Ethernet transport. The internet capability is not required: a router that is
 * offline, or a phone's hotspot with its data off, is a good network for Tinyverse. A VPN network is never chosen
 * itself; one running over Wi-Fi leaves its Wi-Fi network in the list, and binding to that bypasses the VPN. A VPN over
 * mobile data is just mobile data.
 */
public final class TinyverseNetwork {
    private static final Object LOCK = new Object();

    private static ConnectivityManager manager;
    private static final List<Network> local = new ArrayList<>();
    private static Network bound;
    /** The person is on a local network (not mobile data, not loopback): keep the binding on one. */
    private static boolean wantBound;

    private TinyverseNetwork() {}

    /** Registers the network callback once and lists the networks already there. Safe to call again. */
    @SuppressWarnings("deprecation")
    public static void start(Context context) {
        synchronized (LOCK) {
            if (manager != null) return;
            ConnectivityManager cm = (ConnectivityManager) context.getApplicationContext()
                .getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) return;
            try {
                NetworkRequest request = new NetworkRequest.Builder()
                    .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                    .addTransportType(NetworkCapabilities.TRANSPORT_ETHERNET)
                    // Not required (a Wi-Fi without internet qualifies); removed in case a default adds it.
                    .removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                    .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                    .build();
                cm.registerNetworkCallback(request, new Follower());
            } catch (RuntimeException e) {
                return; // Without a callback the list stays as seeded below and is refreshed on each query.
            } finally {
                manager = cm;
            }
            refreshLocked();
        }
    }

    /** Whether a Wi-Fi or Ethernet network is up. */
    public static boolean hasLocalNetwork() {
        synchronized (LOCK) {
            if (manager == null) return false;
            refreshLocked();
            return !local.isEmpty();
        }
    }

    /**
     * Binds the process to a Wi-Fi or Ethernet network, so every socket and name lookup after this goes over it.
     * Returns false (leaving things as they were) when there is none.
     */
    public static boolean bindToLocal() {
        synchronized (LOCK) {
            if (manager == null) return false;
            wantBound = true;
            refreshLocked();
            if (local.isEmpty()) return false;
            if (bound != null && local.contains(bound)) return true;
            return bindLocked(pickLocked());
        }
    }

    /** Lets Android choose the network again (mobile data allowed, or a loopback world). */
    public static void clear() {
        synchronized (LOCK) {
            wantBound = false;
            if (manager == null) return;
            try {
                manager.bindProcessToNetwork(null);
            } catch (RuntimeException ignored) {
            }
            bound = null;
        }
    }

    /** Whether the process is bound to a live local network. For logs and tests. */
    public static boolean isBoundToLocal() {
        synchronized (LOCK) {
            return bound != null && local.contains(bound);
        }
    }

    // ---- inside; LOCK held -----------------------------------------------------------------------------------

    private static boolean isLocal(Network n) {
        NetworkCapabilities nc = manager.getNetworkCapabilities(n);
        if (nc == null) return false;
        if (nc.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) return false;
        return nc.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || nc.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET);
    }

    /** Wi-Fi before Ethernet before anything else: a phone with both usually means Wi-Fi is the one in use. */
    private static Network pickLocked() {
        for (Network n : local) {
            NetworkCapabilities nc = manager.getNetworkCapabilities(n);
            if (nc != null && nc.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) return n;
        }
        return local.get(0);
    }

    private static boolean bindLocked(Network n) {
        try {
            if (!manager.bindProcessToNetwork(n)) return false;
        } catch (RuntimeException e) {
            return false;
        }
        bound = n;
        return true;
    }

    /** Rebuilds the list from Android's own, so a missed callback cannot leave it wrong. */
    @SuppressWarnings("deprecation")
    private static void refreshLocked() {
        local.clear();
        try {
            Network[] all = manager.getAllNetworks();
            if (all != null) for (Network n : all) if (isLocal(n)) local.add(n);
        } catch (RuntimeException ignored) {
        }
    }

    /** Follows changes. Runs on a Java thread; touches only this class's state. */
    private static final class Follower extends ConnectivityManager.NetworkCallback {
        @Override
        public void onAvailable(Network network) {
            synchronized (LOCK) {
                refreshLocked();
                // Bound to nothing live (the old network went away): move to the new one.
                if (wantBound && !local.isEmpty() && (bound == null || !local.contains(bound))) bindLocked(pickLocked());
            }
        }

        @Override
        public void onLost(Network network) {
            synchronized (LOCK) {
                refreshLocked();
                local.remove(network); // The list may still show it for a moment.
                if (!wantBound) return;
                if (!local.isEmpty() && !local.contains(bound)) {
                    bindLocked(pickLocked());
                }
                // Nothing local left: the binding is kept, stale on purpose. Android fails the sockets and lookups of a
                // process bound to a network that has gone, so a reconnect cannot slip onto mobile data. C# sees
                // hasLocalNetwork() turn false and waits; the next bindToLocal() or clear() replaces the binding.
            }
        }
    }
}
