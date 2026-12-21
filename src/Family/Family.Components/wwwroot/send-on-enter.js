// Enter sends a question, Shift+Enter starts a new line. Blazor can't cancel only some key presses, so it is done here.
document.addEventListener('keydown', event => {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing && event.target.matches('textarea[data-send-on-enter]')) {
        event.preventDefault();
        event.target.form?.requestSubmit();
    }
});
