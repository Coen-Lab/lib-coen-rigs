import WorkflowContainer from "./workflow.js"

export default {
    defaultTheme: 'light',
    iconLinks: [{
        icon: 'github',
        href: 'https://github.com/Coen-Lab/lib-coen-rigs',
        title: 'GitHub'
    }],
    start: () => {
        WorkflowContainer.init();
    }
}
