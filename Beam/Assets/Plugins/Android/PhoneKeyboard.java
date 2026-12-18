package com.avtl.beam;

import android.text.Editable;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.view.inputmethod.InputConnectionWrapper;
import android.view.inputmethod.InputMethodManager;
import android.widget.EditText;
import android.widget.Toast;

final class PhoneKeyboard extends EditText {
    private final PcControls pc;
    final PhoneInput input;
    private final Runnable updateBar;
    private final Runnable flush = this::sync;
    private boolean closed;

    PhoneKeyboard(PcControls pc, Runnable updateBar) {
        super(pc.getContext());
        this.pc = pc;
        this.updateBar = updateBar;
        input = new PhoneInput(pc::send);
        setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        setImeOptions(EditorInfo.IME_FLAG_NO_EXTRACT_UI | EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING);
        setFilters(new InputFilter[]{new InputFilter.LengthFilter(256)});
        setImportantForAutofill(IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
        setSaveEnabled(false);
        setTextDirection(TEXT_DIRECTION_FIRST_STRONG);
        setGravity(Gravity.TOP | Gravity.START);
        setHint("Type in any language...");
        setTextSize(18);
        setTextColor(0xfffafafe);
        setHintTextColor(0xffa5a6b2);
        addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            public void onTextChanged(CharSequence s, int start, int before, int count) {}
            public void afterTextChanged(Editable s) { scheduleSync(); }
        });
    }

    void show() {
        requestFocus();
        post(() -> {
            if (!closed && pc.connected())
                getContext().getSystemService(InputMethodManager.class).showSoftInput(this, 0);
        });
    }

    void dismiss() {
        closed = true;
        removeCallbacks(flush);
        input.reset();
        getContext().getSystemService(InputMethodManager.class).hideSoftInputFromWindow(getWindowToken(), 0);
        clearFocus();
    }

    private void scheduleSync() {
        if (closed) return;
        removeCallbacks(flush);
        post(flush);
    }

    private void sync() {
        if (closed || !pc.connected()) return;
        Editable value = getText();
        if (input.modified() && value.length() > 0) {
            int key = PhoneInput.shortcut(Character.codePointAt(value, 0));
            if (key == KeyEvent.KEYCODE_UNKNOWN) {
                input.reset();
                Toast.makeText(getContext(), "Use a Latin letter or number for this shortcut", Toast.LENGTH_SHORT).show();
            } else input.key(key);
            clearBuffer();
            return;
        }
        boolean composing = BaseInputConnection.getComposingSpanStart(value) >= 0;
        input.edit(value.toString(), composing);
        if (!composing && value.length() >= 192) clearBuffer();
    }

    private void clearBuffer() {
        input.reset();
        getText().clear();
        getContext().getSystemService(InputMethodManager.class).restartInput(this);
        updateBar.run();
    }

    void modifier(int index) {
        if (!input.modified()) finishWord();
        input.toggle(index);
        updateBar.run();
        show();
    }

    private void finishWord() {
        BaseInputConnection.removeComposingSpans(getText());
        sync();
        if (getText().length() != 0) clearBuffer();
    }

    void special(int key) {
        if (closed || !pc.connected()) return;
        if (!input.modified()) finishWord();
        input.key(key);
        clearBuffer();
        show();
    }

    void finishTyping() {
        if (!input.modified()) finishWord();
    }

    @Override public InputConnection onCreateInputConnection(EditorInfo info) {
        InputConnection base = super.onCreateInputConnection(info);
        if (base == null) return null;
        return new InputConnectionWrapper(base, false) {
            @Override public boolean finishComposingText() {
                boolean result = super.finishComposingText();
                scheduleSync();
                return result;
            }

            @Override public boolean deleteSurroundingText(int before, int after) {
                if (before > 0 && length() == 0) {
                    special(KeyEvent.KEYCODE_DEL);
                    return true;
                }
                return super.deleteSurroundingText(before, after);
            }

            @Override public boolean sendKeyEvent(KeyEvent event) {
                int key = event.getKeyCode();
                if (key == KeyEvent.KEYCODE_ENTER || (key == KeyEvent.KEYCODE_DEL && length() == 0)) {
                    if (event.getAction() == KeyEvent.ACTION_DOWN) special(key);
                    return true;
                }
                return super.sendKeyEvent(event);
            }
        };
    }
}
