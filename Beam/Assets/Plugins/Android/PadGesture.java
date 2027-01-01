package com.avtl.beam;

// Commit to one gesture until a finger lifts, so a pinch never scrolls as well.
final class PadGesture {
    static final String PROTOCOL = "alvr-beam-input/3";
    private enum Mode { IDLE, PENDING, VERTICAL, HORIZONTAL, ZOOM, LIFTING }
    private Mode mode = Mode.IDLE;
    private final PhoneInput.Sink sink;
    private final float density, slop;
    private final float gain;
    private final PadModifiers modifiers;
    private final boolean atomicWheel;
    private float startX, startY, span, scroll;
    private float firstX, firstY, secondX, secondY;
    private boolean zoomAvailable, tapCandidate;
    private int lastZoom;
    private int zoomPercent;
    private boolean pinchOnly;

    PadGesture(PhoneInput.Sink sink, float density, float slop, float gain, PadModifiers wheelZoom) {
        this(sink,density,slop,gain,wheelZoom,false);
    }

    PadGesture(PhoneInput.Sink sink, float density, float slop, float gain, PadModifiers wheelZoom, boolean atomicWheel) {
        this.sink = sink;
        this.density = density;
        this.slop = slop;
        this.gain = gain;
        modifiers = wheelZoom;
        this.atomicWheel = atomicWheel;
    }

    void begin(float x1, float y1, float x2, float y2, boolean canZoom) {
        end();
        pinchOnly = false;
        firstX = x1;
        firstY = y1;
        secondX = x2;
        secondY = y2;
        startX = (x1+x2)/2;
        startY = (y1+y2)/2;
        span = (float)Math.hypot(x2-x1,y2-y1);
        scroll = 0;
        lastZoom = modifiers == null ? 10000 : 0;
        zoomAvailable = (canZoom || modifiers != null) && span > slop;
        tapCandidate = true;
        mode = Mode.PENDING;
    }

    void beginPinch(float x1, float y1, float x2, float y2) {
        begin(x1,y1,x2,y2,true);
        pinchOnly = true;
    }

    int zoomPercent() { return zoomPercent; }

    void move(float x1, float y1, float x2, float y2) {
        if (mode == Mode.IDLE || mode == Mode.LIFTING) return;
        float centerX = (x1+x2)/2, centerY = (y1+y2)/2;
        float distance = (float)Math.hypot(x2-x1,y2-y1);
        if (mode == Mode.PENDING) {
            float spread = Math.abs(distance-span);
            double travel = Math.hypot(centerX-startX,centerY-startY);
            if (Math.hypot(x1-firstX,y1-firstY) >= slop || Math.hypot(x2-secondX,y2-secondY) >= slop)
                tapCandidate = false;
            if (pinchOnly && (!zoomAvailable || spread < slop)) return;
            if (pinchOnly || zoomAvailable && spread >= slop && spread > travel * 1.25) mode = Mode.ZOOM;
            else if (travel >= slop && (!zoomAvailable || travel >= spread &&
                (x1-firstX)*(x2-secondX)+(y1-firstY)*(y2-secondY) > slop*slop*.25f))
                mode = Math.abs(centerX-startX) > Math.abs(centerY-startY) ? Mode.HORIZONTAL : Mode.VERTICAL;
            else return;
        }
        if (mode == Mode.ZOOM) {
            if (modifiers != null) {
                // Don't replay the entire recognition threshold as one initial wheel jump.
                float offset = distance-span;
                distance = span + Math.copySign(Math.max(0,Math.abs(offset)-slop),offset);
            }
            double ratio = Math.max(.125,Math.min(4,Math.pow(distance/span,gain)));
            zoomPercent = (int)Math.round(ratio*100);
            if (modifiers == null) {
                int zoom = (int)Math.round(ratio*10000);
                if (zoom != lastZoom) {
                    lastZoom = zoom;
                    sink.send(-12,zoom);
                }
            } else {
                // One notch per 10% change. Send fractions immediately, not 120-unit jumps.
                int wheel = (int)Math.round(Math.log(ratio)*120/Math.log(1.1));
                int delta = wheel-lastZoom;
                if (delta != 0) {
                    lastZoom = wheel;
                    if (atomicWheel) sink.send(-18,delta);
                    else {
                        modifiers.zoom(true);
                        sink.send(-3,delta);
                    }
                }
            }
        } else {
            boolean horizontal = mode == Mode.HORIZONTAL;
            scroll += (horizontal ? startX-centerX : centerY-startY)/density*4;
            int delta = Math.round(scroll);
            scroll -= delta;
            startX = centerX;
            startY = centerY;
            if (delta != 0) sink.send(horizontal ? -4 : -3,delta);
        }
    }

    void lift(int lifted, float x1, float y1, float x2, float y2) {
        if (mode != Mode.PENDING || !tapCandidate || Math.hypot(x1-firstX,y1-firstY) >= slop ||
                Math.hypot(x2-secondX,y2-secondY) >= slop) {
            end();
            return;
        }
        if (lifted == 0) {
            firstX = secondX;
            firstY = secondY;
        }
        mode = Mode.LIFTING;
    }

    void remaining(float x, float y) {
        if (mode == Mode.LIFTING && Math.hypot(x-firstX,y-firstY) >= slop) end();
    }

    boolean rightTap(float x, float y, long durationMs) {
        remaining(x,y);
        boolean tap = mode == Mode.LIFTING && durationMs <= 300;
        end();
        return tap;
    }

    void end() {
        zoomPercent = 0;
        boolean zoom = mode == Mode.ZOOM;
        mode = Mode.IDLE;
        if (zoom) {
            if (modifiers == null) sink.send(-12,0);
            else if (!atomicWheel) modifiers.zoom(false);
        }
    }
}
