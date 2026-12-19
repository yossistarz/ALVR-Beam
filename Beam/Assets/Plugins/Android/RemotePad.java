package com.avtl.beam;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;

final class RemotePad extends View {
    private final PcControls pc;
    private final int mode;
    private final float scale;
    private final int slop;
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private float x, y, startX, startY, dx, dy, scroll;
    private boolean drag, moved, multiple;
    private final Runnable hold = () -> startDrag();

    RemotePad(PcControls pc, int mode) {
        super(pc.getContext());
        this.pc = pc;
        this.mode = mode;
        scale = getResources().getDisplayMetrics().density;
        slop = ViewConfiguration.get(getContext()).getScaledTouchSlop();
        setContentDescription(mode == 0 ? "Tap to select. Hold to drag." : mode == 1
            ? "Pinch to select" : "Slide to move. Tap to click. Two fingers to scroll.");
        setBackground(RemotePanel.round(0xff23252e, 26, scale));
        setClipToOutline(true);
    }

    @Override protected void onDraw(Canvas c) {
        float w = getWidth()/scale, h = getHeight()/scale;
        c.scale(scale, scale);
        paint.setColor(0x28ffffff);
        for (float i = w/2 % 17; i < w; i += 17)
            for (float j = h/2 % 17; j < h; j += 17) c.drawCircle(i,j,.85f,paint);
        c.translate(w/2, h/2);
        float r = Math.min(43, (h-92)/3.2f);
        if (r > 12) {
            c.save();
            c.translate(0,-32);
            paint.setColor(0x13ff8452);
            c.drawCircle(0,0,r*1.85f,paint);
            paint.setColor(0xff33292a);
            c.drawCircle(0,0,r*1.47f,paint);
            paint.setColor(isPressed() ? 0xffcc4519 : 0xffff673b);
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
        c.drawText(mode == 0 ? "Tap to select" : mode == 1 ? "Pinch to select" : "Slide to move",0,baseline,paint);
        paint.setFakeBoldText(false);
        paint.setColor(0xffbec1cb);
        paint.setTextSize(13);
        c.drawText(mode == 0 ? "Hold to drag" : mode == 1 ? "Thumb and index finger"
            : "Tap to click · Two fingers to scroll",0,baseline+24,paint);
    }

    private void startDrag() {
        if (!isPressed() || moved || multiple || !pc.connected()) return;
        drag = true;
        pc.send(-5,1);
    }

    void cancel() {
        removeCallbacks(hold);
        if (isPressed() && mode == 0) pc.action("up");
        if (drag) pc.send(-5,0);
        drag = false;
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
                if (mode == 0) pc.action("down");
                else {
                    if (pc.eager()) requestUnbufferedDispatch(e);
                    startX = x = e.getX();
                    startY = y = e.getY();
                    moved = multiple = false;
                    dx = dy = scroll = 0;
                    postDelayed(hold, ViewConfiguration.getLongPressTimeout());
                }
                break;
            case MotionEvent.ACTION_POINTER_DOWN:
                multiple = true;
                y = (e.getY(0) + e.getY(1)) / 2;
                removeCallbacks(hold);
                break;
            case MotionEvent.ACTION_MOVE:
                if (mode != 2 || !isPressed()) break;
                if (multiple) {
                    if (e.getPointerCount() < 2 || drag) break;
                    float center = (e.getY(0) + e.getY(1)) / 2;
                    scroll += (center-y)/scale*4;
                    int delta = Math.round(scroll);
                    if (delta != 0) pc.send(-3,delta);
                    scroll -= delta;
                    y = center;
                } else {
                    if (!moved && !drag && Math.hypot(e.getX()-startX,e.getY()-startY) < slop) break;
                    moved = true;
                    int count = e.getHistorySize();
                    MouseBatch moves = pc.batch(count+1,true,drag);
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
                if (mode == 2 && isPressed() && !drag && !moved && !multiple) {
                    pc.send(-5,1);
                    pc.send(-5,0);
                }
                cancel();
                break;
            case MotionEvent.ACTION_CANCEL: cancel(); break;
        }
        return true;
    }
}
