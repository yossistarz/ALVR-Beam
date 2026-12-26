package com.avtl.beam;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;

final class RemotePad extends View {
    private static final int DRAG_HOLD_MS = 200;
    private final PcControls pc;
    private final int mode;
    private final float scale;
    private final int slop;
    private final BeamStick stick;
    private final PadGesture gesture;
    final PadModifiers modifiers;
    final PadButton left, right;
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private float x, y, startX, startY, dx, dy;
    private boolean drag, moved, multiple;
    private final Runnable hold = this::startDrag;

    RemotePad(PcControls pc, int mode, float zoomGain, boolean wheelZoom, Runnable updateModifiers) {
        super(pc.getContext());
        this.pc = pc;
        this.mode = mode;
        scale = getResources().getDisplayMetrics().density;
        slop = ViewConfiguration.get(getContext()).getScaledTouchSlop();
        stick = new BeamStick(slop,72*scale);
        modifiers = new PadModifiers(pc::sendPadKey,pc::send,updateModifiers);
        gesture = new PadGesture(pc::send,scale,slop,zoomGain,wheelZoom ? modifiers : null);
        left = new PadButton(value -> modifiers.button(-5,value),pc::postDelayed);
        right = new PadButton(value -> modifiers.button(-6,value),pc::postDelayed);
        setContentDescription(mode == 0 ? "Slide for right thumbstick. Tap to select. Hold, then slide to use the trigger and stick together." : mode == 1
            ? "Pinch to select" : "Slide to move. Tap to click. Hold still to drag. Slide two fingers horizontally or vertically to scroll. Tap with two fingers to right-click."
                + (wheelZoom || pc.zoomSupported() ? " Pinch to zoom." : ""));
        setBackground(RemotePanel.round(0xff23252e, 26, scale));
        setClipToOutline(true);
    }

    @Override protected void onDraw(Canvas c) {
        float w = getWidth()/scale, h = getHeight()/scale;
        c.scale(scale, scale);
        paint.setColor(0x28ffffff);
        for (float i = w/2 % 17; i < w; i += 17)
            for (float j = h/2 % 17; j < h; j += 17) c.drawCircle(i,j,.85f,paint);
        if (mode == 0 && stick.active()) {
            c.translate(startX/scale,startY/scale);
            paint.setColor(0x26ff8353);
            c.drawCircle(0,0,72,paint);
            paint.setStyle(Paint.Style.STROKE);
            paint.setStrokeWidth(2);
            paint.setColor(0xb0ff8353);
            c.drawCircle(0,0,72,paint);
            c.drawLine(0,0,stick.x()*72,-stick.y()*72,paint);
            paint.setStyle(Paint.Style.FILL);
            paint.setColor(stick.triggerHeld() ? 0xff66deb2 : 0xffff673b);
            c.drawCircle(stick.x()*72,-stick.y()*72,20,paint);
            paint.setColor(0xffffffff);
            c.drawCircle(stick.x()*72,-stick.y()*72,5,paint);
            return;
        }
        c.translate(w/2, h/2);
        float r = Math.min(43, (h-92)/3.2f);
        if (r > 12) {
            c.save();
            c.translate(0,-32);
            paint.setColor(0x13ff8452);
            c.drawCircle(0,0,r*1.85f,paint);
            paint.setColor(0xff33292a);
            c.drawCircle(0,0,r*1.47f,paint);
            paint.setColor(stick.triggerHeld() ? 0xff66deb2 : isPressed() ? 0xffcc4519 : 0xffff673b);
            c.drawCircle(0,0,r,paint);
            c.scale(r/22,r/22);
            RemotePanel.symbol(c,mode,0xffffffff);
            c.restore();
        }
        paint.setTextAlign(Paint.Align.CENTER);
        paint.setFakeBoldText(true);
        paint.setTextSize(20);
        paint.setColor(0xffffffff);
        float baseline = r > 12 ? r*1.85f : 0;
        c.drawText(drag ? "Left button held" : stick.triggerHeld() ? "Trigger held" : mode == 0 ? "Slide for thumbstick" :
            mode == 1 ? "Pinch to select" : "Slide to move",0,baseline,paint);
        paint.setFakeBoldText(false);
        paint.setColor(0xffbec1cb);
        paint.setTextSize(13);
        c.drawText(drag ? "Slide to drag · Lift to release" : stick.triggerHeld() ? "Slide to move the stick · Lift to release" :
            mode == 0 ? "Tap to select · Hold for trigger" : mode == 1 ? "Thumb and index finger"
            : "Two fingers: tap for right-click · Slide to scroll",0,baseline+24,paint);
    }

    private void startDrag() {
        if (mode == 0) {
            if (stick.hold()) {
                pc.action("down");
                invalidate();
            }
            return;
        }
        if (!isPressed() || moved || multiple || !pc.connected() || right.held()) return;
        drag = left.press(SystemClock.uptimeMillis());
        invalidate();
    }

    void cancel() {
        finish(false);
        left.cancel();
        right.cancel();
        modifiers.reset();
    }

    private void finish(boolean released) {
        removeCallbacks(hold);
        gesture.end();
        if (mode == 0) {
            BeamStick.Gesture result = stick.end();
            if (result == BeamStick.Gesture.TRIGGER) pc.action("up");
            else if (released && result == BeamStick.Gesture.PENDING) pc.action("tap");
            pc.setStick(0);
        }
        if (drag) {
            if (released) left.release(SystemClock.uptimeMillis());
            else left.cancel();
        }
        drag = false;
        if (mode == 2) modifiers.pad(false);
        setPressed(false);
        invalidate();
    }

    @Override protected void onDetachedFromWindow() {
        cancel();
        super.onDetachedFromWindow();
    }

    @Override public boolean onTouchEvent(MotionEvent e) {
        if (mode == 1) return true;
        switch (e.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                setPressed(true);
                invalidate();
                if (mode == 0) {
                    startX = e.getX();
                    startY = e.getY();
                    stick.begin(startX,startY);
                    postDelayed(hold,Math.max(0,e.getDownTime()+BeamStick.HOLD_MS-SystemClock.uptimeMillis()));
                }
                else {
                    modifiers.pad(true);
                    if (pc.eager()) requestUnbufferedDispatch(e);
                    startX = x = e.getX();
                    startY = y = e.getY();
                    moved = left.held() || right.held();
                    multiple = false;
                    dx = dy = 0;
                    postDelayed(hold,Math.max(0,e.getDownTime()+DRAG_HOLD_MS-SystemClock.uptimeMillis()));
                }
                break;
            case MotionEvent.ACTION_POINTER_DOWN:
                if (mode == 0) { cancel(); break; }
                left.finishTap();
                right.finishTap();
                int original = e.getActionIndex() == 0 ? 1 : 0;
                if (multiple || e.getPointerCount() != 2 ||
                    Math.hypot(e.getX(original)-startX,e.getY(original)-startY) >= slop) moved = true;
                multiple = true;
                removeCallbacks(hold);
                if (e.getPointerCount() == 2 && !drag && !left.held() && !right.held())
                    gesture.begin(e.getX(0),e.getY(0),e.getX(1),e.getY(1),pc.zoomSupported());
                else gesture.end();
                break;
            case MotionEvent.ACTION_POINTER_UP:
                if (mode == 2 && e.getPointerCount() == 2 && !moved && !drag &&
                        !left.held() && !right.held() && (e.getFlags() & MotionEvent.FLAG_CANCELED) == 0)
                    gesture.lift(e.getActionIndex(),e.getX(0),e.getY(0),e.getX(1),e.getY(1));
                else gesture.end();
                break;
            case MotionEvent.ACTION_MOVE:
                if (mode == 0 && isPressed()) {
                    for (int i = 0; i < e.getHistorySize(); i++)
                        stick.move(e.getHistoricalX(i),e.getHistoricalY(i));
                    stick.move(e.getX(),e.getY());
                    if (stick.active()) {
                        removeCallbacks(hold);
                        pc.setStick(stick.sample());
                        invalidate();
                    }
                    break;
                }
                if (mode != 2 || !isPressed()) break;
                if (multiple) {
                    if (e.getPointerCount() == 1) gesture.remaining(e.getX(),e.getY());
                    if (e.getPointerCount() != 2 || drag) break;
                    if (left.held() || right.held()) gesture.end();
                    else gesture.move(e.getX(0),e.getY(0),e.getX(1),e.getY(1));
                } else {
                    if (!moved && Math.hypot(e.getX()-startX,e.getY()-startY) < slop) break;
                    // A new pointer movement must not drag a previous short tap.
                    left.finishTap();
                    right.finishTap();
                    moved = true;
                    int count = e.getHistorySize();
                    MouseBatch moves = pc.batch(count+1,true,left.held() || right.held());
                    for (int i = 0; i <= count; i++) {
                        float nx = i < count ? e.getHistoricalX(i) : e.getX();
                        float ny = i < count ? e.getHistoricalY(i) : e.getY();
                        dx += (nx-x)*3/scale;
                        dy += (ny-y)*3/scale;
                        int mx = Math.round(dx), my = Math.round(dy);
                        moves.add(i < count ? e.getHistoricalEventTime(i) : e.getEventTime(),mx,my);
                        dx -= mx;
                        dy -= my;
                        x = nx;
                        y = ny;
                    }
                    pc.move(moves);
                }
                break;
            case MotionEvent.ACTION_UP:
                if (mode == 0 && isPressed()) stick.move(e.getX(),e.getY());
                if (mode == 2 && isPressed() && !drag && !moved && !left.held() && !right.held()) {
                    if (!multiple) left.tap(SystemClock.uptimeMillis());
                    else if (gesture.rightTap(e.getX(),e.getY(),e.getEventTime()-e.getDownTime()))
                        right.tap(SystemClock.uptimeMillis());
                }
                finish(true);
                break;
            case MotionEvent.ACTION_CANCEL: finish(false); break;
        }
        return true;
    }
}
